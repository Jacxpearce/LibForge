// __chkstk for x86-64 Windows (MSVC ABI): probe RAX bytes of stack below RSP, one page at a time.
// Does not move RSP. Preserves all registers. Same algorithm as LLVM compiler-rt.
        .text
        .globl __chkstk
__chkstk:
        push   %rcx
        push   %rax
        cmp    $0x1000,%rax
        lea    24(%rsp),%rcx
        jb     1f
2:
        sub    $0x1000,%rcx
        test   %rcx,(%rcx)
        sub    $0x1000,%rax
        cmp    $0x1000,%rax
        ja     2b
1:
        sub    %rax,%rcx
        test   %rcx,(%rcx)
        pop    %rax
        pop    %rcx
        ret
