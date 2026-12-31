// ------------------------------------------------------------
// Copyright (c) Jiri Polasek. All rights reserved.
// ------------------------------------------------------------

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdio.h>
#include <wchar.h>

// Keep these standalone requests in sync with RegistryLaunch.ParseArguments.
static BOOL is_info_request(int argc, wchar_t **argv)
{
    return argc == 2 && (wcscmp(argv[1], L"--help") == 0 || wcscmp(argv[1], L"-h") == 0 ||
        wcscmp(argv[1], L"/?") == 0 || wcscmp(argv[1], L"--version") == 0 || wcscmp(argv[1], L"-v") == 0);
}

int wmain(int argc, wchar_t **argv)
{
    // Always use the adjacent editor, regardless of the working directory or PATH.
    static wchar_t path[32768];
    DWORD length = GetModuleFileNameW(NULL, path, ARRAYSIZE(path));
    if (length < 5 || length >= ARRAYSIZE(path) || _wcsicmp(path + length - 4, L".com") != 0)
    {
        return 1;
    }

    wcscpy_s(path + length - 4, 5, L".exe");

    // CreateProcessW requires a writable buffer. Preserve quoting and empty arguments verbatim.
    static wchar_t command[32768];
    wcscpy_s(command, ARRAYSIZE(command), GetCommandLineW());
    BOOL wait = is_info_request(argc, argv);
    STARTUPINFOW startup = { sizeof(startup) };
    PROCESS_INFORMATION process;
    if (!CreateProcessW(path, command, NULL, NULL, wait, 0, NULL, NULL, &startup, &process))
    {
        fwprintf(stderr, L"regedit2.exe: Windows error %lu\n", GetLastError());
        return 1;
    }

    CloseHandle(process.hThread);
    DWORD code = 0;
    if (wait && (WaitForSingleObject(process.hProcess, INFINITE) != WAIT_OBJECT_0 ||
                 !GetExitCodeProcess(process.hProcess, &code)))
    {
        code = 1;
    }

    CloseHandle(process.hProcess);
    return (int)code;
}
