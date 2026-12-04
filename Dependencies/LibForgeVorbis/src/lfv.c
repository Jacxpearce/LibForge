/*
 * LibForge native Vorbis encoder wrapper.
 * A small, layout-independent C API over libvorbis/libogg for P/Invoke.
 */
#include <stdlib.h>
#include <string.h>
#include <ogg/ogg.h>
#include <vorbis/codec.h>
#include <vorbis/vorbisenc.h>

#define LFV_API __declspec(dllexport)

typedef struct lfv_enc {
  ogg_stream_state os;
  ogg_page og;
  vorbis_info vi;
  vorbis_comment vc;
  vorbis_dsp_state vd;
  vorbis_block vb;
  int channels;
  int finished;
} lfv_enc;

LFV_API int lfv_version(void) { return 1; }

LFV_API lfv_enc *lfv_create(int channels, int rate, float quality, int serial)
{
  ogg_packet header, header_comm, header_code;
  lfv_enc *e = (lfv_enc *)calloc(1, sizeof(lfv_enc));
  if (!e) return 0;
  e->channels = channels;
  vorbis_info_init(&e->vi);
  if (vorbis_encode_init_vbr(&e->vi, channels, rate, quality) != 0) {
    vorbis_info_clear(&e->vi);
    free(e);
    return 0;
  }
  vorbis_comment_init(&e->vc);
  vorbis_comment_add_tag(&e->vc, "ENCODER", "LibForge");
  vorbis_analysis_init(&e->vd, &e->vi);
  vorbis_block_init(&e->vd, &e->vb);
  ogg_stream_init(&e->os, serial);
  vorbis_analysis_headerout(&e->vd, &e->vc, &header, &header_comm, &header_code);
  ogg_stream_packetin(&e->os, &header);
  ogg_stream_packetin(&e->os, &header_comm);
  ogg_stream_packetin(&e->os, &header_code);
  return e;
}

static void lfv_drain(lfv_enc *e)
{
  ogg_packet op;
  while (vorbis_analysis_blockout(&e->vd, &e->vb) == 1) {
    vorbis_analysis(&e->vb, 0);
    vorbis_bitrate_addblock(&e->vb);
    while (vorbis_bitrate_flushpacket(&e->vd, &op))
      ogg_stream_packetin(&e->os, &op);
  }
}

/* Encodes interleaved float samples. frames == 0 marks the end of the stream. */
LFV_API int lfv_write(lfv_enc *e, const float *interleaved, int frames)
{
  int i, c;
  if (e->finished) return -1;
  if (frames <= 0) {
    vorbis_analysis_wrote(&e->vd, 0);
    e->finished = 1;
  } else {
    float **buf = vorbis_analysis_buffer(&e->vd, frames);
    for (i = 0; i < frames; i++)
      for (c = 0; c < e->channels; c++)
        buf[c][i] = interleaved[i * e->channels + c];
    vorbis_analysis_wrote(&e->vd, frames);
  }
  lfv_drain(e);
  return 0;
}

/*
 * Gets the next finished Ogg page. With force != 0, any buffered data is flushed into a page.
 * Returns 1 and fills the out-parameters if a page was produced, else 0.
 * The pointers stay valid until the next call.
 */
LFV_API int lfv_page(lfv_enc *e, int force,
  const unsigned char **header, int *header_len,
  const unsigned char **body, int *body_len, long long *granule)
{
  int got = force ? ogg_stream_flush(&e->os, &e->og) : ogg_stream_pageout(&e->os, &e->og);
  if (!got) return 0;
  *header = e->og.header;
  *header_len = (int)e->og.header_len;
  *body = e->og.body;
  *body_len = (int)e->og.body_len;
  *granule = (long long)ogg_page_granulepos(&e->og);
  return 1;
}

LFV_API void lfv_destroy(lfv_enc *e)
{
  if (!e) return;
  ogg_stream_clear(&e->os);
  vorbis_block_clear(&e->vb);
  vorbis_dsp_clear(&e->vd);
  vorbis_comment_clear(&e->vc);
  vorbis_info_clear(&e->vi);
  free(e);
}
