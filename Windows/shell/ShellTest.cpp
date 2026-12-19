#include <windows.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <iostream>
#include <filesystem>
#include <fstream>
#include <stdexcept>
#include <string>
#include <vector>

void Check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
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
            Check(SUCCEEDED(command->GetState(nullptr, FALSE, &state)) && state == ECS_HIDDEN, "no selection hidden");
            const std::vector<std::vector<std::filesystem::path>> selections = {
                {text}, {zip}, {temp / L"folder.zip"}, {zip, zip2}, {text, zip}
            };
            for (size_t j = 0; j < selections.size(); ++j) {
                auto items = Items(selections[j]);
                Check(SUCCEEDED(command->GetState(items, FALSE, &state)), "get state");
                items->Release();
                const bool expected = i < 2 || j == 1 || j == 3;
                Check(state == (expected ? ECS_ENABLED : ECS_HIDDEN), "selection visibility");
            }
            Check(command->Invoke(nullptr, nullptr) == E_INVALIDARG, "invalid invoke rejected");
            auto invalidItems = Items({text});
            if (i >= 2) Check(command->Invoke(invalidItems, nullptr) == E_INVALIDARG, "non ZIP extract rejected");
            invalidItems->Release();
            command->Release();
            if (!registered) Check(canUnload() == S_OK, "all COM objects released");
        }
        if (!registered) {
            CLSID unknown{};
            IClassFactory* absent{};
            Check(getClass(unknown, IID_PPV_ARGS(&absent)) == CLASS_E_CLASSNOTAVAILABLE && !absent, "unknown class rejected");
        }
        std::cout << "{\"ok\":true,\"commands\":4,\"selectionCasesPerCommand\":5,\"registered\":"
            << (registered ? "true" : "false") << "}" << std::endl;
    } catch (const std::exception& error) {
        std::cerr << "Shell command self-test failed: " << error.what() << std::endl;
        result = 1;
    }
    if (dll) FreeLibrary(dll);
    if (!temp.empty()) { std::error_code ignored; std::filesystem::remove_all(temp, ignored); }
    CoUninitialize();
    return result;
}
