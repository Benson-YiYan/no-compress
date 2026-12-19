#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <shellapi.h>
#include <atomic>
#include <new>
#include <string>

namespace {
HMODULE moduleHandle{};
std::atomic<long> liveObjects{};
std::atomic<long> serverLocks{};
constexpr CLSID commandIds[] = {
    {0x68bc6d10, 0x4507, 0x4c44, {0x9c, 0x30, 0x88, 0x48, 0x23, 0xab, 0xc1, 0x01}},
    {0x68bc6d10, 0x4507, 0x4c44, {0x9c, 0x30, 0x88, 0x48, 0x23, 0xab, 0xc1, 0x02}},
    {0x68bc6d10, 0x4507, 0x4c44, {0x9c, 0x30, 0x88, 0x48, 0x23, 0xab, 0xc1, 0x03}},
    {0x68bc6d10, 0x4507, 0x4c44, {0x9c, 0x30, 0x88, 0x48, 0x23, 0xab, 0xc1, 0x04}}
};
constexpr const wchar_t* titles[] = {L"膨胀到……", L"膨胀到当前文件夹", L"解膨到……", L"解膨到当前文件夹"};
constexpr const wchar_t* actions[] = {L"inflate-to", L"inflate-here", L"extract-to", L"extract-here"};

std::wstring AppPath() {
    wchar_t path[32768]{};
    const DWORD length = GetModuleFileNameW(moduleHandle, path, ARRAYSIZE(path));
    if (!length || length >= ARRAYSIZE(path)) return {};
    std::wstring result(path, length);
    const auto separator = result.find_last_of(L"\\/");
    if (separator == std::wstring::npos) return {};
    return result.substr(0, separator + 1) + L"NoCompress.exe";
}

// Windows CommandLineToArgvW quoting, including a trailing backslash.
std::wstring Quote(const std::wstring& value) {
    std::wstring result = L"\"";
    size_t slashes = 0;
    for (const wchar_t ch : value) {
        if (ch == L'\\') { ++slashes; continue; }
        result.append(ch == L'"' ? slashes * 2 + 1 : slashes, L'\\');
        slashes = 0;
        result += ch;
    }
    result.append(slashes * 2, L'\\');
    result += L'"';
    return result;
}

class Command final : public IExplorerCommand {
    std::atomic<ULONG> refs_{1};
    const unsigned index_;
public:
    explicit Command(unsigned index) : index_(index) { ++liveObjects; }
    ~Command() { --liveObjects; }
    IFACEMETHODIMP QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == IID_IUnknown || iid == __uuidof(IExplorerCommand)) {
            *out = static_cast<IExplorerCommand*>(this); AddRef(); return S_OK;
        }
        return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    IFACEMETHODIMP_(ULONG) Release() override { const ULONG n = --refs_; if (!n) delete this; return n; }
    IFACEMETHODIMP GetTitle(IShellItemArray*, LPWSTR* out) override {
        return out ? SHStrDupW(titles[index_], out) : E_POINTER;
    }
    IFACEMETHODIMP GetIcon(IShellItemArray*, LPWSTR* out) override try {
        if (!out) return E_POINTER;
        *out = nullptr;
        const auto app = AppPath();
        if (app.empty()) return E_FAIL;
        return SHStrDupW((L"\"" + app + L"\",0").c_str(), out);
    } catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }
      catch (...) { return E_FAIL; }
    IFACEMETHODIMP GetToolTip(IShellItemArray*, LPWSTR* out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        return E_NOTIMPL;
    }
    IFACEMETHODIMP GetCanonicalName(GUID* out) override {
        if (!out) return E_POINTER;
        *out = commandIds[index_]; return S_OK;
    }
    IFACEMETHODIMP GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* out) override {
        if (!out) return E_POINTER;
        *out = ECS_HIDDEN;
        if (!items) return S_OK;
        DWORD count{};
        if (FAILED(items->GetCount(&count)) || !count) return S_OK;
        for (DWORD i = 0; i < count; ++i) {
            IShellItem* item{};
            if (FAILED(items->GetItemAt(i, &item))) return S_OK;
            SFGAOF attributes{};
            const HRESULT hr = item->GetAttributes(SFGAO_FILESYSTEM, &attributes);
            LPWSTR path{};
            const HRESULT pathHr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
            item->Release();
            // A real ZIP may advertise SFGAO_FOLDER because Explorer treats it as a
            // compressed-folder namespace. Check the physical filesystem instead.
            const DWORD fileAttributes = index_ >= 2 && path ? GetFileAttributesW(path) : INVALID_FILE_ATTRIBUTES;
            const bool eligible = SUCCEEDED(hr) && (attributes & SFGAO_FILESYSTEM)
                && SUCCEEDED(pathHr) && path
                && (index_ < 2 || (fileAttributes != INVALID_FILE_ATTRIBUTES
                    && !(fileAttributes & FILE_ATTRIBUTE_DIRECTORY)
                    && _wcsicmp(PathFindExtensionW(path), L".zip") == 0));
            CoTaskMemFree(path);
            if (!eligible) return S_OK;
        }
        *out = ECS_ENABLED; return S_OK;
    }
    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override try {
        if (!items) return E_INVALIDARG;
        EXPCMDSTATE state{};
        GetState(items, FALSE, &state);
        if (state != static_cast<EXPCMDSTATE>(ECS_ENABLED)) return E_INVALIDARG;
        const auto app = AppPath();
        if (app.empty()) return E_FAIL;
        DWORD count{};
        HRESULT hr = items->GetCount(&count);
        if (FAILED(hr)) return hr;
        for (DWORD i = 0; i < count; ++i) {
            IShellItem* item{};
            hr = items->GetItemAt(i, &item);
            if (FAILED(hr)) return hr;
            LPWSTR path{};
            hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
            item->Release();
            if (FAILED(hr)) return hr;
            const std::wstring args = std::wstring(L"--action ") + actions[index_] + L" " + Quote(path);
            CoTaskMemFree(path);
            SHELLEXECUTEINFOW info{sizeof(info)};
            info.fMask = SEE_MASK_FLAG_NO_UI;
            info.lpFile = app.c_str();
            info.lpParameters = args.c_str();
            info.nShow = SW_SHOWNORMAL;
            if (!ShellExecuteExW(&info)) return HRESULT_FROM_WIN32(GetLastError());
        }
        return S_OK;
    } catch (const std::bad_alloc&) { return E_OUTOFMEMORY; }
      catch (...) { return E_FAIL; }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* out) override {
        if (!out) return E_POINTER;
        *out = ECF_DEFAULT; return S_OK;
    }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** out) override {
        if (!out) return E_POINTER;
        *out = nullptr; return E_NOTIMPL;
    }
};

class Factory final : public IClassFactory {
    std::atomic<ULONG> refs_{1};
    const unsigned index_;
public:
    explicit Factory(unsigned index) : index_(index) { ++liveObjects; }
    ~Factory() { --liveObjects; }
    IFACEMETHODIMP QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid == IID_IUnknown || iid == IID_IClassFactory) {
            *out = static_cast<IClassFactory*>(this); AddRef(); return S_OK;
        }
        return E_NOINTERFACE;
    }
    IFACEMETHODIMP_(ULONG) AddRef() override { return ++refs_; }
    IFACEMETHODIMP_(ULONG) Release() override { const ULONG n = --refs_; if (!n) delete this; return n; }
    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto command = new(std::nothrow) Command(index_);
        if (!command) return E_OUTOFMEMORY;
        const HRESULT hr = command->QueryInterface(iid, out);
        command->Release();
        return hr;
    }
    IFACEMETHODIMP LockServer(BOOL lock) override {
        if (lock) ++serverLocks; else --serverLocks;
        return S_OK;
    }
};
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) { moduleHandle = instance; DisableThreadLibraryCalls(instance); }
    return TRUE;
}

STDAPI DllCanUnloadNow() { return !liveObjects && !serverLocks ? S_OK : S_FALSE; }
STDAPI DllGetClassObject(REFCLSID clsid, REFIID iid, void** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    for (unsigned i = 0; i < ARRAYSIZE(commandIds); ++i) {
        if (clsid == commandIds[i]) {
            auto factory = new(std::nothrow) Factory(i);
            if (!factory) return E_OUTOFMEMORY;
            const HRESULT hr = factory->QueryInterface(iid, out);
            factory->Release();
            return hr;
        }
    }
    return CLASS_E_CLASSNOTAVAILABLE;
}
