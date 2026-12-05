/* SDL2- und SDL3-Beispiel: dieselbe Szene wird mit der jeweiligen API gebaut. */
#if SDL_DEMO_VERSION == 3
#include <SDL3/SDL.h>
#else
#include <SDL2/SDL.h>
#endif
#include <stdio.h>

#if SDL_DEMO_VERSION == 3
#define FAILED(x) (!(x))
#define RECT SDL_FRect
#define KEY_DOWN SDL_EVENT_KEY_DOWN
#define MOUSE_DOWN SDL_EVENT_MOUSE_BUTTON_DOWN
#define CLOSE SDL_EVENT_QUIT
#define RIGHT SDLK_RIGHT
#define KEY(e) ((e).key.key)
#define FILL SDL_RenderFillRect
#else
#define FAILED(x) ((x) < 0)
#define RECT SDL_Rect
#define KEY_DOWN SDL_KEYDOWN
#define MOUSE_DOWN SDL_MOUSEBUTTONDOWN
#define CLOSE SDL_QUIT
#define RIGHT SDLK_RIGHT
#define KEY(e) ((e).key.keysym.sym)
#define FILL SDL_RenderFillRect
#endif

int main(void)
{
    int result = 1, x = 40, mx = 200, my = 120, moving = 0;
    SDL_Window *window = NULL;
    SDL_Renderer *renderer = NULL;
    if (FAILED(SDL_Init(SDL_INIT_VIDEO))) goto end;
#if SDL_DEMO_VERSION == 3
    window = SDL_CreateWindow("SDL3 Beispiel", 320, 240, 0);
    if (window) renderer = SDL_CreateRenderer(window, "software");
#else
    window = SDL_CreateWindow("SDL2 Beispiel", SDL_WINDOWPOS_UNDEFINED, SDL_WINDOWPOS_UNDEFINED, 320, 240, 0);
    if (window) renderer = SDL_CreateRenderer(window, -1, SDL_RENDERER_SOFTWARE);
#endif
    if (!renderer) goto end;
    fprintf(stderr, "demo%d bereit\n", SDL_DEMO_VERSION);
    for (;;) {
        SDL_Event event;
        while (SDL_PollEvent(&event)) {
            if (event.type == CLOSE) { result = 0; goto end; }
            if (event.type == KEY_DOWN && KEY(event) == RIGHT) {
                x += 16;
                if (x > 280) x = 40;
                moving = 1;
                fprintf(stderr, "demo%d taste %d\n", SDL_DEMO_VERSION, x);
            }
            if (event.type == MOUSE_DOWN) {
                mx = (int)event.button.x;
                my = (int)event.button.y;
                fprintf(stderr, "demo%d maus %d %d\n", SDL_DEMO_VERSION, mx, my);
            }
        }
        RECT a = { x, 40, 50, 40 }, b = { mx, my, 30, 30 };
        if (FAILED(SDL_SetRenderDrawColor(renderer, 20, 30, 40, 255)) || FAILED(SDL_RenderClear(renderer)) ||
            FAILED(SDL_SetRenderDrawColor(renderer, 240, 60, 30, 255)) || FAILED(FILL(renderer, &a)) ||
            FAILED(SDL_SetRenderDrawColor(renderer, 20, 180, 240, 255)) || FAILED(FILL(renderer, &b))) goto end;
#if SDL_DEMO_VERSION == 3
        if (FAILED(SDL_RenderPresent(renderer))) goto end;
#else
        SDL_RenderPresent(renderer);
#endif
        if (moving) { x++; if (x > 280) x = 40; }
        SDL_Delay(30);
    }
end:
    if (result) fprintf(stderr, "demo%d Fehler: %s\n", SDL_DEMO_VERSION, SDL_GetError());
    if (renderer) SDL_DestroyRenderer(renderer);
    if (window) SDL_DestroyWindow(window);
    SDL_Quit();
    return result;
}
