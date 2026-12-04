#!/bin/bash
# Cross-compiles LibForgeVorbis.dll (libogg + libvorbis + libvorbisenc + lfv wrapper) for Windows
# using clang/lld only. The C runtime functions are imported from msvcrt.dll.
set -e
ARCH=$1   # x64 or x86
SRC=${XIPH_SRC:?set XIPH_SRC to a folder containing the ogg and vorbis checkouts}
OUT=$(dirname "$0")/../$ARCH
mkdir -p $OUT/obj
if [ $ARCH = x64 ]; then TRIPLE=x86_64-pc-windows-msvc; MACH=x64; DLLTOOLM=i386:x86-64;
else TRIPLE=i686-pc-windows-msvc; MACH=x86; DLLTOOLM=i386; fi
CFLAGS="--target=$TRIPLE -O2 -ffreestanding -fno-stack-protector -D_CRT_SECURE_NO_WARNINGS -DNDEBUG -I$(dirname "$0")/inc -I$SRC/ogg/include -I$SRC/vorbis/include -I$SRC/vorbis/lib -w"
[ $ARCH = x86 ] && CFLAGS="$CFLAGS -msse2"
FILES="$SRC/ogg/src/bitwise.c $SRC/ogg/src/framing.c"
for f in analysis bitrate block codebook envelope floor0 floor1 info lookup lpc lsp mapping0 mdct psy registry res0 sharedbook smallft synthesis vorbisenc window; do FILES="$FILES $SRC/vorbis/lib/$f.c"; done
FILES="$FILES $(dirname "$0")/lfv.c $(dirname "$0")/crtstub.c"
OBJS=""
for f in $FILES; do o=$OUT/obj/$(basename $f .c).obj; clang $CFLAGS -c $f -o $o; OBJS="$OBJS $o"; done
clang --target=$TRIPLE -c $(dirname "$0")/chkstk_$ARCH.S -o $OUT/obj/chkstk.obj; OBJS="$OBJS $OUT/obj/chkstk.obj"
# import library for msvcrt.dll
llvm-dlltool -m $DLLTOOLM -d $(dirname "$0")/msvcrt.def -l $OUT/msvcrt.lib $([ $ARCH = x86 ] && echo -k)
lld-link /errorlimit:0 /dll /nodefaultlib /entry:_DllMainCRTStartup$([ $ARCH = x86 ] && echo @12) /machine:$MACH $([ $ARCH = x86 ] && echo /safeseh:no) /out:$OUT/LibForgeVorbis.dll $OBJS $OUT/msvcrt.lib
