/* Gastprobe: Ein Signal unterbricht das Present eines inaktiven Fensters. */
#define _GNU_SOURCE
#include <SDL3/SDL.h>
#include <pthread.h>
#include <signal.h>
#include <stdio.h>
#include <sys/syscall.h>
#include <unistd.h>

static pid_t main_tid;

static void *send_term(void *unused)
{
    (void)unused;
    SDL_Delay(1500);
    fprintf(stderr, "eintr signal-senden\n");
    if (syscall(SYS_tgkill, getpid(), main_tid, SIGTERM) != 0)
        fprintf(stderr, "eintr signal-fehler\n");
    return NULL;
}

static bool draw(SDL_Window *window, Uint8 red)
{
    SDL_Surface *surface = SDL_GetWindowSurface(window);
    return surface && SDL_FillSurfaceRect(surface, NULL, SDL_MapSurfaceRGB(surface, red, 64, 128)) &&
           SDL_UpdateWindowSurface(window);
}

int main(void)
{
    SDL_Window *first = NULL, *second = NULL;
    pthread_t sender;
    int result = 1;
    bool started = false;
    if (!SDL_Init(SDL_INIT_VIDEO)) goto done;
    first = SDL_CreateWindow("EINTR hinten", 320, 200, 0);
    if (!first || !draw(first, 80)) goto done;
    second = SDL_CreateWindow("EINTR vorn", 320, 200, 0);
    if (!second || !draw(second, 160)) goto done;
    SDL_Delay(1000);
    SDL_PumpEvents();
    /* Hat das hintere Fenster Fokus, blockiert Present nicht und die Probe wuerde ohne EINTR bestehen. */
    if (SDL_GetKeyboardFocus() == first) {
        fprintf(stderr, "eintr fenster-aktiv\n");
        goto done;
    }
    main_tid = (pid_t)syscall(SYS_gettid);
    if (main_tid <= 0 || pthread_create(&sender, NULL, send_term, NULL) != 0) goto done;
    started = true;
    fprintf(stderr, "eintr present-begin\n");
    if (!draw(first, 90)) goto done;
    fprintf(stderr, "eintr present-zurueck\n");
    Uint64 deadline = SDL_GetTicks() + 5000;
    while (SDL_GetTicks() < deadline) {
        SDL_Event event;
        while (SDL_PollEvent(&event)) {
            if (event.type == SDL_EVENT_QUIT) {
                fprintf(stderr, "eintr quit\n");
                result = 0;
                goto done;
            }
        }
        SDL_Delay(10);
    }
done:
    if (started) pthread_join(sender, NULL);
    if (result) fprintf(stderr, "eintr fehler %s\n", SDL_GetError());
    if (second) SDL_DestroyWindow(second);
    if (first) SDL_DestroyWindow(first);
    SDL_Quit();
    return result;
}
