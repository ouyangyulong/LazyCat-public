// LazyCat's read-only adapter for jxrlib. The upstream BSD license ships with LazyCat.
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <CoreGraphics/CoreGraphics.h>
#include <JXRGlue.h>

#define EXPORT __attribute__((visibility("default")))
typedef int (*ReadCallback)(void *, void *, size_t);
typedef int (*SeekCallback)(void *, uint64_t);
typedef struct {
    struct WMPStream stream;
    ReadCallback read;
    SeekCallback seek;
    void *user;
    uint64_t length, position;
    PKImageDecode *decoder;
    PKCodecFactory *factory;
    PKFormatConverter *converter;
    PKPixelInfo pixels;
    int channels, premultiplied;
    CGColorSpaceRef cmyk;
} Session;
typedef struct { int width, height, orientation; float dpi_x, dpi_y; } ImageInfo;

static Session *owner(struct WMPStream *stream) { return (Session *)stream->state.pvObj; }
static ERR close_stream(struct WMPStream **stream) { (void)stream; return 0; }
static Bool eos(struct WMPStream *stream) { Session *s = owner(stream); return s->position >= s->length; }
static ERR read_stream(struct WMPStream *stream, void *buffer, size_t count) {
    Session *s = owner(stream);
    // The codec speculatively reads an 8 KiB bit window beyond its final packet.
    // Match fread's partial fill, with deterministic padding and an EOF result.
    size_t available = (size_t)min((uint64_t)count, s->length - s->position);
    if (s->read(s->user, buffer, available)) return WMP_errFileIO;
    if (available < count) memset((unsigned char *)buffer + available, 0, count - available);
    s->position += available; return available == count ? 0 : WMP_errFileIO;
}
static ERR write_stream(struct WMPStream *stream, const void *buffer, size_t count) {
    (void)stream; (void)buffer; (void)count; return WMP_errFileIO;
}
static ERR set_position(struct WMPStream *stream, size_t position) {
    Session *s = owner(stream);
    if (position > s->length || s->seek(s->user, position)) return WMP_errFileIO;
    s->position = position; return 0;
}
static ERR get_position(struct WMPStream *stream, size_t *position) { *position = (size_t)owner(stream)->position; return 0; }

EXPORT void lazycat_jxr_close(Session *s) {
    if (!s) return;
    if (s->converter) s->converter->Release(&s->converter);
    if (s->decoder) s->decoder->Release(&s->decoder);
    if (s->factory) s->factory->Release(&s->factory);
    if (s->cmyk) CGColorSpaceRelease(s->cmyk);
    free(s);
}

EXPORT int lazycat_jxr_open(ReadCallback read, SeekCallback seek, void *user, uint64_t length, Session **result, ImageInfo *info) {
    ERR error = WMP_errSuccess;
    Session *s = NULL;
    if (!result || !info || !read || !seek || length < 8 || length > SIZE_MAX) return WMP_errInvalidParameter;
    *result = NULL;
    s = calloc(1, sizeof(*s));
    if (!s) return WMP_errOutOfMemory;
    s->read = read; s->seek = seek; s->user = user; s->length = length;
    s->stream.state.pvObj = s;
    s->stream.Close = close_stream; s->stream.EOS = eos;
    s->stream.Read = read_stream; s->stream.Write = write_stream;
    s->stream.SetPos = set_position; s->stream.GetPos = get_position;
    // This caps each upstream allocation, not the aggregate process footprint.
    PKAlloc_SetLimit(256U * 1024 * 1024);
    if ((error = PKImageDecode_Create_WMP(&s->decoder)) < 0) goto failed;
    if ((error = s->decoder->Initialize(s->decoder, &s->stream)) < 0) goto failed;
    WmpDEMisc *metadata = &s->decoder->WMP.wmiDEMisc;
    if (!metadata->uImageByteCount || metadata->uImageOffset > length
        || metadata->uImageByteCount > length - metadata->uImageOffset
        || metadata->uAlphaOffset > length
        // The reference encoder writes an absolute end offset in AlphaByteCount.
        // Accept that legacy representation as well as a conventional length.
        || (metadata->uAlphaByteCount > length - metadata->uAlphaOffset
            && (metadata->uAlphaByteCount <= metadata->uAlphaOffset || metadata->uAlphaByteCount > length))) {
        error = WMP_errFileIO; goto failed;
    }
    info->width = (int)s->decoder->uWidth; info->height = (int)s->decoder->uHeight;
    info->orientation = s->decoder->WMP.wmiI.oOrientation;
    s->decoder->GetResolution(s->decoder, &info->dpi_x, &info->dpi_y);
    if (info->width <= 0 || info->height <= 0 || info->orientation < 0 || info->orientation > 7) { error = WMP_errInvalidParameter; goto failed; }
    // Apply orientation after bounded banded decode, which cannot itself rotate.
    s->decoder->WMP.wmiI.oOrientation = O_NONE;
    s->pixels.pGUIDPixFmt = &s->decoder->guidPixFormat;
    if ((error = PixelFormatLookup(&s->pixels, LOOKUP_FORWARD)) < 0) goto failed;
    if (s->pixels.cfColorFormat == CMYK && !(s->pixels.grBit & PK_pixfmtHasAlpha)
        && (s->pixels.cbitUnit == 32 || s->pixels.cbitUnit == 64)) {
        uint32_t count = 0;
        s->decoder->GetColorContext(s->decoder, NULL, &count);
        if (count && count <= 4U * 1024 * 1024) {
            unsigned char *data = malloc(count);
            if (!data) { error = WMP_errOutOfMemory; goto failed; }
            if (!s->decoder->GetColorContext(s->decoder, data, &count)) {
                CFDataRef profile = CFDataCreate(NULL, data, count);
                if (profile) { s->cmyk = CGColorSpaceCreateWithICCData(profile); CFRelease(profile); }
            }
            free(data);
            if (s->cmyk && CGColorSpaceGetModel(s->cmyk) != kCGColorSpaceModelCMYK) { CGColorSpaceRelease(s->cmyk); s->cmyk = NULL; }
        }
        if (!s->cmyk) s->cmyk = CGColorSpaceCreateDeviceCMYK();
        if (!s->cmyk) { error = WMP_errUnsupportedFormat; goto failed; }
        s->channels = 4;
        goto configured;
    }
    if ((error = PKCreateCodecFactory(&s->factory, WMP_SDK_VERSION)) < 0) goto failed;
    if ((error = s->factory->CreateFormatConverter(&s->converter)) < 0) goto failed;
    const PKPixelFormatGUID *targets[] = { &GUID_PKPixelFormat32bppRGBA, &GUID_PKPixelFormat24bppRGB,
        &GUID_PKPixelFormat8bppGray, &GUID_PKPixelFormat32bppPRGBA };
    for (int i = 0; i < 4; i++) {
        error = s->converter->Initialize(s->converter, s->decoder, NULL, *targets[i]);
        if (error >= 0) { s->channels = i == 1 ? 3 : i == 2 ? 1 : 4; s->premultiplied = i == 3; break; }
    }
    if (error < 0) goto failed;
configured:
    s->decoder->WMP.wmiI.cfColorFormat = s->pixels.cfColorFormat;
    s->decoder->WMP.wmiI.bdBitDepth = s->pixels.bdBitDepth;
    s->decoder->WMP.wmiI.cBitsPerUnit = s->pixels.cbitUnit;
    s->decoder->WMP.wmiSCP.uAlphaMode = (s->pixels.grBit & PK_pixfmtHasAlpha) ? 2 : 0;
    *result = s; return 0;
failed:
    lazycat_jxr_close(s); return error;
}

EXPORT int lazycat_jxr_profile(Session *s, unsigned char *buffer, uint32_t *size) {
    if (!s || !size) return WMP_errInvalidParameter;
    if (s->cmyk) { *size = 0; return 0; } // Native CMYK conversion already produces sRGB.
    return s->decoder->GetColorContext(s->decoder, buffer, size);
}

EXPORT int lazycat_jxr_decode(Session *s, int factor, unsigned char *bgra, int width, int height, int output_stride) {
    ERR error = WMP_errSuccess;
    unsigned char *band = NULL;
    if (!s || !bgra || factor < 1 || factor > 16 || (factor & (factor - 1))) return WMP_errInvalidParameter;
    CWMImageInfo *image = &s->decoder->WMP.wmiI;
    if (width != (s->decoder->uWidth + factor - 1) / factor || height != (s->decoder->uHeight + factor - 1) / factor
        || (int64_t)width * 4 > output_stride) return WMP_errInvalidParameter;
    image->cThumbnailWidth = width; image->cThumbnailHeight = height;
    image->cROILeftX = image->cROITopY = 0; image->cROIWidth = width; image->cROIHeight = height;
    image->bSkipFlexbits = FALSE;
    if (factor > 1 && (image->cfColorFormat == YUV_420 || image->cfColorFormat == YUV_422)) image->cfColorFormat = YUV_444;
    size_t stride = ((size_t)width * max(s->pixels.cbitUnit, (U32)s->channels * 8) + 7) / 8;
    int rows = 16 / factor;
    if (stride > UINT32_MAX || stride > 64U * 1024 * 1024 / rows) return WMP_errOutOfMemory;
    band = malloc(stride * rows);
    if (!band) return WMP_errOutOfMemory;
    for (int y = 0; y < height; y += rows) {
        if (s->read(s->user, NULL, 0)) { error = WMP_errFileIO; break; }
        int count = min(rows, height - y);
        memset(band, 0, stride * rows);
        PKRect rectangle = { 0, y, width, count };
        error = s->cmyk ? s->decoder->Copy(s->decoder, &rectangle, band, (U32)stride)
            : s->converter->Copy(s->converter, &rectangle, band, (U32)stride);
        if (error < 0) break;
        if (s->cmyk) {
            // Compact 16-bit CMYK to its display precision in the existing band.
            if (s->pixels.cbitUnit == 64)
                for (int row = 0; row < count; row++)
                    for (int x = 0; x < width * 4; x++) band[stride * row + x] = ((uint16_t *)(band + stride * row))[x] >> 8;
            CGDataProviderRef provider = CGDataProviderCreateWithData(NULL, band, stride * count, NULL);
            CGImageRef image = provider ? CGImageCreate(width, count, 8, 32, stride, s->cmyk, kCGImageAlphaNone,
                provider, NULL, false, kCGRenderingIntentDefault) : NULL;
            CGColorSpaceRef srgb = CGColorSpaceCreateWithName(kCGColorSpaceSRGB);
            CGContextRef output = srgb ? CGBitmapContextCreate(bgra + (size_t)output_stride * y, width, count, 8,
                output_stride, srgb, kCGImageAlphaPremultipliedFirst | kCGBitmapByteOrder32Little) : NULL;
            if (image && output) CGContextDrawImage(output, CGRectMake(0, 0, width, count), image);
            else error = WMP_errUnsupportedFormat;
            if (output) CGContextRelease(output);
            if (srgb) CGColorSpaceRelease(srgb);
            if (image) CGImageRelease(image);
            if (provider) CGDataProviderRelease(provider);
            if (error < 0) break;
            continue;
        }
        for (int row = 0; row < count; row++) {
            const unsigned char *source = band + stride * row;
            unsigned char *destination = bgra + (size_t)output_stride * (y + row);
            for (int x = 0; x < width; x++) {
                unsigned int a = s->channels == 4 ? source[3] : 255;
                unsigned int r = source[0], g = s->channels == 1 ? r : source[1], b = s->channels == 1 ? r : source[2];
                if (!s->premultiplied) { r = (r * a + 127) / 255; g = (g * a + 127) / 255; b = (b * a + 127) / 255; }
                destination[0] = b; destination[1] = g; destination[2] = r; destination[3] = a;
                source += s->channels; destination += 4;
            }
        }
    }
    free(band); return error;
}
