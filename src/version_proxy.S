.intel_syntax noprefix
.text

.extern InitRealVersionDll

.macro DEFINE_PROXY name
    .extern real_\name
    .globl proxy_\name
    .def proxy_\name; .scl 2; .type 32; .endef
    .p2align 4
proxy_\name:
    mov rax, qword ptr [rip + real_\name]
    test rax, rax
    jnz .Ljump_\name
    push rcx
    push rdx
    push r8
    push r9
    push r10
    push r11
    sub rsp, 40
    call InitRealVersionDll
    add rsp, 40
    pop r11
    pop r10
    pop r9
    pop r8
    pop rdx
    pop rcx
    mov rax, qword ptr [rip + real_\name]
    test rax, rax
    jz .Lfail_\name
.Ljump_\name:
    jmp rax
.Lfail_\name:
    xor eax, eax
    ret
.endm

DEFINE_PROXY GetFileVersionInfoA
DEFINE_PROXY GetFileVersionInfoByHandle
DEFINE_PROXY GetFileVersionInfoExA
DEFINE_PROXY GetFileVersionInfoExW
DEFINE_PROXY GetFileVersionInfoSizeA
DEFINE_PROXY GetFileVersionInfoSizeExA
DEFINE_PROXY GetFileVersionInfoSizeExW
DEFINE_PROXY GetFileVersionInfoSizeW
DEFINE_PROXY GetFileVersionInfoW
DEFINE_PROXY VerFindFileA
DEFINE_PROXY VerFindFileW
DEFINE_PROXY VerInstallFileA
DEFINE_PROXY VerInstallFileW
DEFINE_PROXY VerLanguageNameA
DEFINE_PROXY VerLanguageNameW
DEFINE_PROXY VerQueryValueA
DEFINE_PROXY VerQueryValueW
