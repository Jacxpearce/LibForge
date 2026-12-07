# LibForgeVorbis

A native Vorbis encoder for the Clone Hero converter. It's the official Xiph
**libogg** and **libvorbis** compiled into one DLL with a small C wrapper (`src/lfv.c`).
It encodes several times faster than the pure C# OggVorbisEncoder, which LibForge still
uses as a fallback if this DLL is missing or can't load.

| File | For |
|---|---|
| `x64/LibForgeVorbis.dll` | 64-bit processes (the normal case) |
| `x86/LibForgeVorbis.dll` | 32-bit processes |

The build copies both into `x64\` and `x86\` folders next to `ForgeTool.exe` and `ForgeToolGUI.exe`.

## Source

- libogg: https://github.com/xiph/ogg at `06a5e0262cdc28aa4ae6797627a783b5010440f0`
- libvorbis: https://github.com/xiph/vorbis at `1b75110b5a2754ba1931d82dd83cb822b266a21d`

Both are BSD-licensed; see `licenses/`.

## Rebuilding

The DLLs are cross-compiled with clang and lld-link, with no Windows SDK. The C runtime
functions come from `msvcrt.dll`, `src/inc` holds minimal C headers, and
`src/chkstk_*.S` provides the stack-probe routine normally supplied by the MSVC runtime.

```sh
git clone https://github.com/xiph/ogg    xiph/ogg
git clone https://github.com/xiph/vorbis xiph/vorbis
XIPH_SRC=$PWD/xiph src/build.sh x64
XIPH_SRC=$PWD/xiph src/build.sh x86
```

## API (`src/lfv.c`)

```c
lfv_enc *lfv_create(int channels, int rate, float quality, int serial); // NULL if unsupported
int      lfv_write(lfv_enc *e, const float *interleaved, int frames);   // frames = 0 ends the stream
int      lfv_page(lfv_enc *e, int force, const unsigned char **header, int *header_len,
                  const unsigned char **body, int *body_len, long long *granule);
void     lfv_destroy(lfv_enc *e);
```
