/* ZehOS-Tonausgabe fuer ClassiCube (AUD-9): Geraeusche ueber /dev/dsp (OSS-Teilmenge, AUD-3), Musik nicht.
 * Funktionsliste wie src/Audio_Null.c. Das Spiel ist kooperativ (CC_BUILD_COOPTHREADED) und darf nie blockieren:
 * /dev/dsp ist O_NONBLOCK, was nicht in den Ring des Mischers passt, bleibt in pending und wird in PollBusy und
 * AudioBackend_Tick weitergeschrieben. Je Kontext ein open (ein Strom des Mischers); der Pool hat 8 Kontexte,
 * der Kernel erlaubt 16 Stroeme je Prozess. */
#include "Core.h"

#if CC_AUD_BACKEND == CC_AUD_BACKEND_ZEHOS
#include <errno.h>
#include <fcntl.h>
#include <string.h>
#include <sys/ioctl.h>
#include <sys/soundcard.h>
#include <unistd.h>
#include "Chat.h"
#include "Platform.h"

struct AudioContext {
	int count; /* _AudioBase.h (AudioPool_Play): 0 = Kontext noch nicht geoeffnet */
	int fd;    /* -1: kein Audiogeraet, der Kontext spielt stumm */
	int channels, sampleRate, volume;
	cc_int16* pending;
	cc_uint32 pendingSize, pendingOffset; /* in Bytes */
};

#define AUDIO_OVERRIDE_ALLOC
#include "_AudioBase.h"

static cc_bool noDeviceReported;

cc_bool AudioBackend_Init(void) { return true; }

static void ZehOS_WritePending(struct AudioContext* ctx);
void AudioBackend_Tick(void) {
	int i;
	for (i = 0; i < POOL_MAX_CONTEXTS; i++)
	{
		if (context_pool[i].count) ZehOS_WritePending(&context_pool[i]);
	}
}

void AudioBackend_Free(void) { }

cc_result Audio_Init(struct AudioContext* ctx, int buffers) {
	int fd = open("/dev/dsp", O_WRONLY | O_NONBLOCK | O_CLOEXEC);
	if (fd < 0 && errno != ENODEV) return errno;

	if (fd < 0 && !noDeviceReported) {
		/* Einmal je Programmlauf; das Spiel laeuft stumm weiter (Lautstaerke-Option bleibt). 0x84 = ae in Codepage 437. */
		noDeviceReported = true;
		Chat_AddRaw("&eKein Audioger\x84t");
		/* Auch auf stdout (LINUXRUN OUT), damit die Gastprobe die Meldung ohne Bildauswertung belegt. */
		Platform_LogConst("ZEHOS_AUDIO kein Audiogeraet");
	}
	ctx->count         = buffers;
	ctx->fd            = fd;
	ctx->channels      = 0;
	ctx->sampleRate    = 0;
	ctx->volume        = 100;
	ctx->pending       = NULL;
	ctx->pendingSize   = 0;
	ctx->pendingOffset = 0;
	return 0;
}

void Audio_Close(struct AudioContext* ctx) {
	if (!ctx->count) return;
	if (ctx->fd >= 0) {
		ioctl(ctx->fd, SNDCTL_DSP_RESET, 0);
		close(ctx->fd);
	}
	Mem_Free(ctx->pending);
	ctx->pending       = NULL;
	ctx->pendingSize   = 0;
	ctx->pendingOffset = 0;
	ctx->fd            = -1;
	ctx->count         = 0;
}

void Audio_SetVolume(struct AudioContext* ctx, int volume) { ctx->volume = volume; }


/*########################################################################################################################*
*------------------------------------------------------Stream context-----------------------------------------------------*
*#########################################################################################################################*/
/* Musik ist im Paket abgeschaltet (CC_BUILD_NOMUSIC): keine freien Musikstuecke. */
cc_result StreamContext_SetFormat(struct AudioContext* ctx, int channels, int sampleRate, int playbackRate) {
	return ERR_NOT_SUPPORTED;
}

cc_result StreamContext_Enqueue(struct AudioContext* ctx, struct AudioChunk* chunk) {
	return ERR_NOT_SUPPORTED;
}

cc_result StreamContext_Play(struct AudioContext* ctx) {
	return ERR_NOT_SUPPORTED;
}

cc_result StreamContext_Pause(struct AudioContext* ctx) {
	return ERR_NOT_SUPPORTED;
}

cc_result StreamContext_Update(struct AudioContext* ctx, int* inUse) {
	return ERR_NOT_SUPPORTED;
}


/*########################################################################################################################*
*------------------------------------------------------Sound context------------------------------------------------------*
*#########################################################################################################################*/
/* Schreibt so viel von pending, wie der Ring nimmt; EAGAIN ist kein Fehler. Andere Fehler verwerfen den Rest (stumm). */
static void ZehOS_WritePending(struct AudioContext* ctx) {
	ssize_t n;
	while (ctx->fd >= 0 && ctx->pendingOffset < ctx->pendingSize) {
		n = write(ctx->fd, (cc_uint8*)ctx->pending + ctx->pendingOffset, ctx->pendingSize - ctx->pendingOffset);
		if (n > 0) { ctx->pendingOffset += (cc_uint32)n; continue; }
		if (n < 0 && errno == EINTR) continue;
		if (n == 0 || errno != EAGAIN) ctx->pendingOffset = ctx->pendingSize;
		return;
	}
}

cc_bool SoundContext_FastPlay(struct AudioContext* ctx, struct AudioData* data) { return true; }

cc_result SoundContext_PlayData(struct AudioContext* ctx, struct AudioData* data) {
	int channels   = data->channels;
	int sampleRate = Audio_AdjustSampleRate(data->sampleRate, data->rate);
	cc_uint32 size = data->chunk.size & ~1u;
	cc_int16* copy;
	cc_uint32 i;
	if (ctx->fd < 0) return 0;

	/* Format nur bei Aenderung setzen: der Kontext ist hier frei (Pool spielt nur auf nicht beschaeftigten Kontexten),
	 * das Setzen verwirft hoechstens Reste im Ring. Der Kernel klemmt die Rate auf 8000..48000 (metal-Schritte, 140 %). */
	if (channels != ctx->channels) {
		int v = channels;
		if (ioctl(ctx->fd, SNDCTL_DSP_CHANNELS, &v) < 0) return errno;
		ctx->channels = channels;
	}
	if (sampleRate != ctx->sampleRate) {
		int v = sampleRate;
		if (ioctl(ctx->fd, SNDCTL_DSP_SPEED, &v) < 0) return errno;
		ctx->sampleRate = sampleRate;
	}

	if (ctx->pendingSize < size || !ctx->pending) {
		copy = (cc_int16*)Mem_TryRealloc(ctx->pending, size ? size : 2, 1);
		if (!copy) return ERR_OUT_OF_MEMORY;
		ctx->pending = copy;
	}
	/* Lautstaerke auf eine Kopie (die Geraeuschdaten teilen sich alle Kontexte), Rechnung wie ApplyVolume in _AudioBase.h */
	copy = ctx->pending;
	Mem_Copy(copy, data->chunk.data, size);
	if (ctx->volume < 100) {
		for (i = 0; i < size / 2; i++) copy[i] = (cc_int16)(copy[i] * ctx->volume / 100);
	}
	ctx->pendingSize   = size;
	ctx->pendingOffset = 0;
	ZehOS_WritePending(ctx);
	return 0;
}

cc_result SoundContext_PollBusy(struct AudioContext* ctx, cc_bool* isBusy) {
	int delay = 0;
	ZehOS_WritePending(ctx);
	if (ctx->fd >= 0 && ctx->pendingOffset >= ctx->pendingSize && ioctl(ctx->fd, SNDCTL_DSP_GETODELAY, &delay) < 0) delay = 0;
	*isBusy = ctx->fd >= 0 && (ctx->pendingOffset < ctx->pendingSize || delay > 0);
	return 0;
}


/*########################################################################################################################*
*--------------------------------------------------------Audio misc-------------------------------------------------------*
*#########################################################################################################################*/
cc_bool Audio_DescribeError(cc_result res, cc_string* dst) {
	String_AppendConst(dst, strerror(res));
	return true;
}

cc_result Audio_AllocChunks(cc_uint32 size, struct AudioChunk* chunks, int numChunks) {
	cc_uint8* dst = (cc_uint8*)Mem_TryAlloc(numChunks, size);
	int i;
	if (!dst) return ERR_OUT_OF_MEMORY;

	for (i = 0; i < numChunks; i++)
	{
		chunks[i].data = dst + size * i;
		chunks[i].size = size;
	}
	return 0;
}

void Audio_FreeChunks(struct AudioChunk* chunks, int numChunks) {
	Mem_Free(chunks[0].data);
}
#endif
