// _chkstk / _alloca_probe for 32-bit Windows (MSVC ABI): probe EAX bytes, then move ESP down by EAX.
// Same algorithm as LLVM compiler-rt.
        .text
        .globl __chkstk
        .globl __alloca_probe
__chkstk:
__alloca_probe:
        push   %ecx
        cmp    $0x1000,%eax
        lea    8(%esp),%ecx
        jb     1f
2:
        sub    $0x1000,%ecx
        test   %ecx,(%ecx)
        sub    $0x1000,%eax
        cmp    $0x1000,%eax
        ja     2b
1:
        sub    %eax,%ecx
        test   %ecx,(%ecx)
        lea    4(%esp),%eax
        mov    %ecx,%esp
        mov    -4(%eax),%ecx
        push   (%eax)
        sub    %esp,%eax
        ret
