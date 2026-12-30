/* Fusion Desk ????????????????????????????????????? */
#include <windows.h>

#define THREAD_HIDE_FROM_DEBUGGER 0x11

void *memset(void *dst, int value, size_t count)
{
    unsigned char *p = (unsigned char *)dst;
    while (count--) *p++ = (unsigned char)value;
    return dst;
}

void *memcpy(void *dst, const void *src, size_t count)
{
    unsigned char *d = (unsigned char *)dst;
    const unsigned char *s = (const unsigned char *)src;
    while (count--) *d++ = *s++;
    return dst;
}

static void HideCurrentThread(void)
{
    typedef LONG (NTAPI *NtSetInformationThreadFn)(HANDLE, ULONG, PVOID, ULONG);
    HMODULE ntdll = GetModuleHandleW(L"ntdll.dll");
    if (!ntdll) return;
    NtSetInformationThreadFn hide = (NtSetInformationThreadFn)GetProcAddress(ntdll, "NtSetInformationThread");
    if (hide) hide(GetCurrentThread(), THREAD_HIDE_FROM_DEBUGGER, 0, 0);
}

static void ReplaceUnicodeString(unsigned char *field, const wchar_t *text, int chars)
{
    unsigned short max = *(unsigned short *)(field + 2);
    wchar_t *buffer = *(wchar_t **)(field + 8);
    if (!buffer || max < chars + 1) return;
    for (int i = 0; i < chars; ++i) buffer[i] = text[i];
    buffer[chars] = 0;
    *(unsigned short *)field = (unsigned short)(chars * 2);
}

/* ?? PEB ???????????????????????????? */
static void DisguiseSelf(void)
{
    unsigned char *peb = (unsigned char *)__readgsqword(0x60);
    if (!peb) return;
    unsigned char *params = *(unsigned char **)(peb + 0x20);
    if (!params) return;
    static const wchar_t image[] = L"C:\\Windows\\System32\\RuntimeBroker.exe";
    static const wchar_t command[] = L"\"C:\\Windows\\System32\\RuntimeBroker.exe\" -Embedding";
    static const wchar_t name[] = L"RuntimeBroker.exe";
    int imageChars = (int)(sizeof(image) / sizeof(image[0]) - 1);
    int nameChars = (int)(sizeof(name) / sizeof(name[0]) - 1);
    ReplaceUnicodeString(params + 0x60, image, imageChars);
    ReplaceUnicodeString(params + 0x70, command, (int)(sizeof(command) / sizeof(command[0]) - 1));

    /* 主模块的 LDR 名称与 ImagePathName 共用缓冲区：同步改写 LDR 条目的长度与 BaseDllName，
       否则模块链会保留原路径的尾部，变成 C:\Windows\System32\RuntimeBroker.exe\...\RuntimeBroker.exe。 */
    unsigned char *ldr = *(unsigned char **)(peb + 0x18);
    if (!ldr) return;
    unsigned char *first = *(unsigned char **)(ldr + 0x20);
    if (!first) return;
    unsigned char *entry = first - 0x10;
    unsigned char *full = entry + 0x48;
    unsigned char *base = entry + 0x58;
    wchar_t *buffer = *(wchar_t **)(full + 8);
    unsigned short max = *(unsigned short *)(full + 2);
    if (!buffer || max < imageChars + 1) return;
    for (int i = 0; i < imageChars; ++i) buffer[i] = image[i];
    buffer[imageChars] = 0;
    *(unsigned short *)(full + 0) = (unsigned short)(imageChars * 2);
    wchar_t *baseBuffer = buffer + (imageChars - nameChars);
    for (int i = 0; i < nameChars; ++i) baseBuffer[i] = name[i];
    baseBuffer[nameChars] = 0;
    *(unsigned short *)(base + 0) = (unsigned short)(nameChars * 2);
    *(unsigned short *)(base + 2) = (unsigned short)((nameChars + 1) * 2);
    *(wchar_t **)(base + 8) = baseBuffer;
}

static unsigned long ParentPidFromCommandLine(void)
{
    const wchar_t *cmd = GetCommandLineW();
    if (!cmd) return 0;
    const wchar_t *end = cmd;
    while (*end) ++end;
    while (end > cmd && (end[-1] == L' ' || end[-1] == L'\t')) --end;
    while (end > cmd && end[-1] != L' ' && end[-1] != L'\t') --end;
    unsigned long value = 0;
    while (*end >= L'0' && *end <= L'9')
    {
        value = value * 10 + (unsigned long)(*end - L'0');
        ++end;
    }
    return value;
}

void __stdcall Entry(void)
{
    unsigned long parent = ParentPidFromCommandLine();
    HideCurrentThread();
    DisguiseSelf();
    if (parent)
    {
        HANDLE host = OpenProcess(SYNCHRONIZE, FALSE, parent);
        if (host)
        {
            WaitForSingleObject(host, INFINITE);
            CloseHandle(host);
        }
    }
    ExitProcess(0);
}
