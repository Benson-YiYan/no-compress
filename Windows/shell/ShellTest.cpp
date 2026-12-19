#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <atomic>
#include <algorithm>
#include <cstdint>
#include <iostream>
#include <filesystem>
#include <fstream>
#include <iomanip>
#include <stdexcept>
#include <string>
#include <vector>

void Check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

// A filesystem directory selection preserving a trailing backslash. Explorer
// usually normalizes that away, but the command line must also handle this form.
class DirectorySelection final : public IShellItem, public IShellItemArray {
    std::atomic<ULONG> refs_{1};
    const std::wstring path_;
public:
    explicit DirectorySelection(std::wstring path) : path_(std::move(path)) {}
    IFACEMETHODIMP QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == IID_IUnknown || iid == __uuidof(IShellItem)) *out = static_cast<IShellItem*>(this);
        else if (iid == __uuidof(IShellItemArray)) *out = static_cast<IShellItemArray*>(this);
        else return E_NOINTERFACE;
        AddRef(); return S_OK;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    IFACEMETHODIMP_(ULONG) Release() override { const auto n = --refs_; if (!n) delete this; return n; }
    IFACEMETHODIMP BindToHandler(IBindCtx*, REFGUID, REFIID, void**) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetParent(IShellItem**) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetDisplayName(SIGDN type, LPWSTR* out) override {
        return type == SIGDN_FILESYSPATH ? SHStrDupW(path_.c_str(), out) : E_NOTIMPL;
    }
    IFACEMETHODIMP GetAttributes(SFGAOF mask, SFGAOF* out) override {
        if (!out) return E_POINTER;
        *out = mask & (SFGAO_FILESYSTEM | SFGAO_FOLDER); return S_OK;
    }
    IFACEMETHODIMP Compare(IShellItem*, SICHINTF, int*) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetPropertyStore(GETPROPERTYSTOREFLAGS, REFIID, void**) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetPropertyDescriptionList(REFPROPERTYKEY, REFIID, void**) override { return E_NOTIMPL; }
    IFACEMETHODIMP GetAttributes(SIATTRIBFLAGS, SFGAOF mask, SFGAOF* out) override { return GetAttributes(mask, out); }
    IFACEMETHODIMP GetCount(DWORD* out) override {
        if (!out) return E_POINTER;
        *out = 1; return S_OK;
    }
    IFACEMETHODIMP GetItemAt(DWORD index, IShellItem** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (index) return E_INVALIDARG;
        *out = static_cast<IShellItem*>(this); AddRef(); return S_OK;
    }
    IFACEMETHODIMP EnumItems(IEnumShellItems**) override { return E_NOTIMPL; }
};

void DumpUtf16(const char* label, const std::wstring& value) {
    std::cerr << label << " (" << value.size() << " UTF-16 units):";
    for (const wchar_t ch : value) {
        std::cerr << " " << std::hex << std::setfill('0') << std::setw(4) << static_cast<std::uint16_t>(ch);
    }
    std::cerr << std::dec << std::setfill(' ') << std::endl;
}

void TestInvoke(IExplorerCommand* command, IShellItemArray* items, const std::filesystem::path& reports,
                const std::wstring& action) {
    // PIDL resolution can expand RUNNER~1 / other 8.3 names. Invoke must pass
    // exactly the path supplied by the Shell, rather than the input to SHParseDisplayName.
    DWORD itemCount{};
    Check(SUCCEEDED(items->GetCount(&itemCount)), "fixture selection count");
    std::vector<std::wstring> expectedPaths;
    for (DWORD i = 0; i < itemCount; ++i) {
        IShellItem* item{};
        Check(SUCCEEDED(items->GetItemAt(i, &item)), "fixture selection item");
        LPWSTR path{};
        const HRESULT hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
        item->Release();
        Check(SUCCEEDED(hr) && path, "fixture Shell display path");
        expectedPaths.emplace_back(path);
        CoTaskMemFree(path);
    }
    std::filesystem::create_directories(reports);
    Check(SetEnvironmentVariableW(L"NOCOMPRESS_SHELL_TEST_REPORT_DIR", reports.c_str()) != FALSE, "fixture environment");
    Check(SUCCEEDED(command->Invoke(items, nullptr)), "Invoke success");
    std::vector<std::filesystem::path> files;
    const ULONGLONG deadline = GetTickCount64() + 10000;
    do {
        files.clear();
        for (const auto& entry : std::filesystem::directory_iterator(reports)) {
            if (entry.path().extension() == L".args") files.push_back(entry.path());
        }
        if (files.size() >= expectedPaths.size()) break;
        Sleep(25);
    } while (GetTickCount64() < deadline);
    Check(files.size() == expectedPaths.size(), "fixture process count");
    auto remaining = expectedPaths;
    for (const auto& file : files) {
        std::ifstream in(file, std::ios::binary);
        std::uint32_t count{};
        in.read(reinterpret_cast<char*>(&count), sizeof(count));
        Check(in.good() && count == 3, "fixture argc");
        std::vector<std::wstring> args;
        for (std::uint32_t i = 0; i < count; ++i) {
            std::uint32_t length{};
            in.read(reinterpret_cast<char*>(&length), sizeof(length));
            Check(in.good() && length < 32768, "fixture argument length");
            std::wstring arg(length, L'\0');
            in.read(reinterpret_cast<char*>(arg.data()), length * sizeof(wchar_t));
            Check(in.good(), "fixture argument bytes");
            args.push_back(std::move(arg));
        }
        Check(args[0] == L"--action" && args[1] == action, "fixture action");
        const auto match = std::find(remaining.begin(), remaining.end(), args[2]);
        if (match == remaining.end()) {
            DumpUtf16("actual", args[2]);
            for (const auto& path : remaining) DumpUtf16("expected", path);
        }
        Check(match != remaining.end(), "fixture exact Unicode path");
        remaining.erase(match);
    }
    Check(remaining.empty(), "every selection invoked once");
}

IShellItemArray* Items(const std::vector<std::filesystem::path>& paths) {
    std::vector<PIDLIST_ABSOLUTE> pidls;
    for (const auto& path : paths) {
        PIDLIST_ABSOLUTE pidl{};
        Check(SUCCEEDED(SHParseDisplayName(path.c_str(), nullptr, &pidl, 0, nullptr)), "SHParseDisplayName");
        pidls.push_back(pidl);
    }
    IShellItemArray* items{};
    const HRESULT hr = SHCreateShellItemArrayFromIDLists(static_cast<UINT>(pidls.size()),
        const_cast<PCIDLIST_ABSOLUTE*>(pidls.data()), &items);
    for (auto pidl : pidls) CoTaskMemFree(pidl);
    Check(SUCCEEDED(hr), "SHCreateShellItemArrayFromIDLists");
    return items;
}

int wmain(int argc, wchar_t** argv) {
    if (argc != 2) return 2;
    const bool registered = std::wstring(argv[1]) == L"--registered";
    const HRESULT initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    if (FAILED(initialized)) return 2;
    HMODULE dll{};
    std::filesystem::path temp;
    int result = 0;
    try {
        if (!registered) {
            dll = LoadLibraryW(argv[1]);
            Check(dll != nullptr, "LoadLibrary");
        }
        const auto getClass = reinterpret_cast<HRESULT(STDAPICALLTYPE*)(REFCLSID, REFIID, void**)>(
            dll ? GetProcAddress(dll, "DllGetClassObject") : nullptr);
        const auto canUnload = reinterpret_cast<HRESULT(STDAPICALLTYPE*)()>(dll ? GetProcAddress(dll, "DllCanUnloadNow") : nullptr);
        if (!registered) {
            Check(getClass && canUnload, "DLL exports");
            Check(canUnload() == S_OK, "initial unload state");
        }
        wchar_t root[MAX_PATH]{};
        Check(GetTempPathW(ARRAYSIZE(root), root) > 0, "temp path");
        temp = std::filesystem::path(root) / (L"NoCompressShell-" + std::to_wstring(GetCurrentProcessId()));
        std::filesystem::create_directories(temp / L"folder.zip");
        const auto text = temp / L"有 空格.txt";
        const auto zip = temp / L"有 空格.ZIP";
        const auto zip2 = temp / L"second.zip";
        const auto trailingDirectory = temp / L"中文 空格目录";
        std::filesystem::create_directories(trailingDirectory);
        std::ofstream(text) << "test";
        const unsigned char emptyZip[] = {
            0x50, 0x4b, 0x05, 0x06, 0, 0, 0, 0, 0, 0, 0,
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
        };
        for (const auto& path : {zip, zip2}) {
            std::ofstream stream(path, std::ios::binary);
            stream.write(reinterpret_cast<const char*>(emptyZip), sizeof(emptyZip));
        }
        const wchar_t* titles[] = {L"膨胀到……", L"膨胀到当前文件夹", L"解膨到……", L"解膨到当前文件夹"};
        const wchar_t* actions[] = {L"inflate-to", L"inflate-here", L"extract-to", L"extract-here"};
        for (unsigned i = 0; i < 4; ++i) {
            CLSID clsid{0x68bc6d10, 0x4507, 0x4c44, {0x9c, 0x30, 0x88, 0x48, 0x23, 0xab, 0xc1, static_cast<BYTE>(1 + i)}};
            IExplorerCommand* command{};
            if (registered) {
                const HRESULT hr = CoCreateInstance(clsid, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&command));
                if (FAILED(hr)) std::cerr << "CoCreateInstance command " << i << " HRESULT=0x" << std::hex << hr << std::dec << std::endl;
                Check(SUCCEEDED(hr), "registered COM activation");
            } else {
                IClassFactory* factory{};
                Check(SUCCEEDED(getClass(clsid, IID_PPV_ARGS(&factory))), "get factory");
                Check(canUnload() == S_FALSE, "factory lifetime");
                Check(SUCCEEDED(factory->CreateInstance(nullptr, IID_PPV_ARGS(&command))), "create command");
                factory->Release();
            }
            LPWSTR title{};
            Check(SUCCEEDED(command->GetTitle(nullptr, &title)), "get title");
            Check(std::wstring(title) == titles[i], "title matches");
            CoTaskMemFree(title);
            GUID canonical{};
            Check(SUCCEEDED(command->GetCanonicalName(&canonical)) && canonical == clsid, "canonical name");
            LPWSTR icon{};
            Check(SUCCEEDED(command->GetIcon(nullptr, &icon)), "icon");
            Check(std::wstring(icon).find(L"NoCompress.exe") != std::wstring::npos, "icon app path");
            CoTaskMemFree(icon);
            EXPCMDSTATE state{};
            Check(SUCCEEDED(command->GetState(nullptr, FALSE, &state)) && state == static_cast<EXPCMDSTATE>(ECS_HIDDEN), "no selection hidden");
            const std::vector<std::vector<std::filesystem::path>> selections = {
                {text}, {zip}, {temp / L"folder.zip"}, {zip, zip2}, {text, zip}
            };
            for (size_t j = 0; j < selections.size(); ++j) {
                auto items = Items(selections[j]);
                Check(SUCCEEDED(command->GetState(items, FALSE, &state)), "get state");
                items->Release();
                const bool expected = i < 2 || j == 1 || j == 3;
                Check(state == static_cast<EXPCMDSTATE>(expected ? ECS_ENABLED : ECS_HIDDEN), "selection visibility");
            }
            Check(command->Invoke(nullptr, nullptr) == E_INVALIDARG, "invalid invoke rejected");
            auto invalidItems = Items({text});
            if (i >= 2) Check(command->Invoke(invalidItems, nullptr) == E_INVALIDARG, "non ZIP extract rejected");
            invalidItems->Release();
            if (!registered) {
                auto single = Items({zip});
                TestInvoke(command, single, temp / (L"invoke-single-" + std::to_wstring(i)), actions[i]);
                single->Release();
                auto multiple = Items({zip, zip2});
                TestInvoke(command, multiple, temp / (L"invoke-multiple-" + std::to_wstring(i)), actions[i]);
                multiple->Release();
                if (i < 2) {
                    const std::wstring path = trailingDirectory.wstring() + L"\\";
                    auto trailing = new DirectorySelection(path);
                    TestInvoke(command, trailing, temp / (L"invoke-trailing-" + std::to_wstring(i)), actions[i]);
                    trailing->Release();
                }
            }
            command->Release();
            if (!registered) Check(canUnload() == S_OK, "all COM objects released");
        }
        if (!registered) {
            CLSID unknown{};
            IClassFactory* absent{};
            Check(getClass(unknown, IID_PPV_ARGS(&absent)) == CLASS_E_CLASSNOTAVAILABLE && !absent, "unknown class rejected");
        }
        std::cout << "{\"ok\":true,\"commands\":4,\"selectionCasesPerCommand\":5,\"registered\":"
            << (registered ? "true" : "false") << ",\"successfulInvokeCases\":" << (registered ? 0 : 10) << "}" << std::endl;
    } catch (const std::exception& error) {
        std::cerr << "Shell command self-test failed: " << error.what() << std::endl;
        result = 1;
    }
    if (dll) FreeLibrary(dll);
    SetEnvironmentVariableW(L"NOCOMPRESS_SHELL_TEST_REPORT_DIR", nullptr);
    if (!temp.empty()) { std::error_code ignored; std::filesystem::remove_all(temp, ignored); }
    CoUninitialize();
    return result;
}
