/* SDL3-Beispiel fuer PCM-Ausgabe ueber den Standard-Audiostream. */
#include <SDL3/SDL.h>
#include <stdio.h>

#define RATE 48000
#define SAMPLES (RATE / 2)

static Sint16 tone[SAMPLES];

static SDL_AudioStream *open_audio(void)
{
    const SDL_AudioSpec format = { SDL_AUDIO_S16, 1, RATE };
    if (!SDL_InitSubSystem(SDL_INIT_AUDIO)) {
        return NULL;
    }
    return SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &format, NULL, NULL);
}

int main(void)
{
    if (!SDL_Init(SDL_INIT_VIDEO)) {
        fprintf(stderr, "Ton: %s\n", SDL_GetError());
        return 1;
    }
    SDL_Window *window = SDL_CreateWindow("SDL3 Ton - Leertaste", 320, 160, 0);
    if (!window) {
        fprintf(stderr, "Ton: %s\n", SDL_GetError());
        SDL_Quit();
        return 1;
    }

    // ZehOS zeigt das Fenster erst an, wenn mindestens ein Bild vorliegt.
    SDL_Surface *surface = SDL_GetWindowSurface(window);
    if (!surface || !SDL_FillSurfaceRect(surface, NULL, SDL_MapSurfaceRGB(surface, 20, 30, 40)) ||
        !SDL_UpdateWindowSurface(window)) {
        fprintf(stderr, "Ton: %s\n", SDL_GetError());
        SDL_DestroyWindow(window);
        SDL_Quit();
        return 1;
    }

    for (int i = 0; i < SAMPLES; i++) {
        tone[i] = (Sint16)(12000.0f * SDL_sinf(2.0f * SDL_PI_F * 523.0f * (float)i / RATE));
    }
    SDL_AudioStream *stream = open_audio();
    if (!stream || !SDL_ResumeAudioStreamDevice(stream)) {
        printf("Ton: %s\n", SDL_GetError());
        if (stream) {
            SDL_DestroyAudioStream(stream);
            stream = NULL;
        }
    }
    puts("Ton bereit");
    fflush(stdout);

    bool running = true;
    while (running) {
        SDL_Event event;
        while (SDL_PollEvent(&event)) {
            if (event.type == SDL_EVENT_QUIT ||
                (event.type == SDL_EVENT_KEY_DOWN && event.key.key == SDLK_ESCAPE)) {
                running = false;
            } else if (event.type == SDL_EVENT_KEY_DOWN && event.key.key == SDLK_SPACE && !event.key.repeat && stream) {
                if (!SDL_ClearAudioStream(stream) || !SDL_PutAudioStreamData(stream, tone, sizeof(tone)) ||
                    !SDL_FlushAudioStream(stream)) {
                    printf("Ton: %s\n", SDL_GetError());
                    fflush(stdout);
                }
            }
        }
        SDL_Delay(10);
    }
    if (stream) {
        SDL_DestroyAudioStream(stream);
    }
    SDL_DestroyWindow(window);
    SDL_Quit();
    return 0;
}
