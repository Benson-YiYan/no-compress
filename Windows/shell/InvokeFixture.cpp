#include <windows.h>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <string>

int wmain(int argc, wchar_t** argv) {
    wchar_t directory[32768]{};
    const DWORD length = GetEnvironmentVariableW(L"NOCOMPRESS_SHELL_TEST_REPORT_DIR", directory, ARRAYSIZE(directory));
    if (!length || length >= ARRAYSIZE(directory)) return 2;
    try {
        const auto prefix = std::filesystem::path(directory) / std::to_wstring(GetCurrentProcessId());
        const auto pending = prefix.wstring() + L".pending";
        std::ofstream out(pending, std::ios::binary);
        const std::uint32_t count = static_cast<std::uint32_t>(argc - 1);
        out.write(reinterpret_cast<const char*>(&count), sizeof(count));
        for (int i = 1; i < argc; ++i) {
            const std::wstring value(argv[i]);
            const std::uint32_t size = static_cast<std::uint32_t>(value.size());
            out.write(reinterpret_cast<const char*>(&size), sizeof(size));
            out.write(reinterpret_cast<const char*>(value.data()), size * sizeof(wchar_t));
        }
        out.close();
        if (!out) return 3;
        std::filesystem::rename(pending, prefix.wstring() + L".args");
    } catch (...) { return 4; }
    return 0;
}
