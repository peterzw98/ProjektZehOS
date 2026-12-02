// ZehOS-Plattformschicht fuer doomgeneric, native Fassung (N5-E; GPL-2.0-or-later, wie doomgeneric).
// Gleiche Bedienung wie doomgeneric_zehos.c (Wasm), aber als Linux-x64-Programm ueber libzehos (/dev/zehos) statt zehos_v1.
// Unterschied zur Wasm-Fassung: Tasten und Zeiger kommen aus einem einzigen Ereignisstrom (poll_event), nicht aus zwei Puffern.

#include <errno.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <time.h>

#include <zehos/zehos.h>

#include "d_event.h"
#include "doomgeneric.h"
#include "doomkeys.h"

extern int gametic;
// Gebaut mit CMAP256: struct color aus i_video.h hat genau das Layout 0x00RRGGBB eines uint32_t.
extern uint32_t colors[256];

// Pixel des Desktopzeigers sind feiner als DOS-Mausschritte; Faktor 4 dreht mit Standardempfindlichkeit spuerbar.
#define MOUSE_TURN_SCALE 4
#define KEY_QUEUE_SIZE 64

static int window = -1;
static int mouse_captured;
static int mouse_buttons;
// Tasten aus dem Ereignisstrom warten hier, bis DG_GetKey sie einzeln abholt.
static struct { int pressed; unsigned char key; } key_queue[KEY_QUEUE_SIZE];
static unsigned key_head, key_count;

static unsigned char translate(int32_t code)
{
    static const char letters[] = "\0\0" "1234567890-=" "\0\0" "qwertyuiop[]" "\0\0" "asdfghjkl;'`" "\0\\" "zxcvbnm,./";
    switch (code)
    {
        case 72: case 17: return KEY_UPARROW;
        case 80: case 31: return KEY_DOWNARROW;
        case 75: return KEY_LEFTARROW;
        case 77: return KEY_RIGHTARROW;
        case 30: return KEY_STRAFE_L;
        case 32: return KEY_STRAFE_R;
        case 29: return KEY_FIRE;
        case 57: return KEY_USE;
        case 42: case 54: return KEY_RSHIFT;
        case 28: return KEY_ENTER;
        case 15: return KEY_TAB;
        // Backspace erreicht das Menue auch bei bereits freigegebenem Zeiger.
        case 1: case 14: return KEY_ESCAPE;
        default: break;
    }
    if (code >= 59 && code <= 68) return (unsigned char)(KEY_F1 + (code - 59));
    if (code >= 0 && code < (int32_t)sizeof(letters) - 1 && letters[code] != 0) return (unsigned char)letters[code];
    return 0;
}

static void push_key(int pressed, unsigned char key)
{
    // Ein Loslassen darf nie verloren gehen, sonst haengt die Taste im Spiel; nur ein volles Druecken wird verworfen.
    if (key_count == KEY_QUEUE_SIZE) { if (pressed) return; key_count--; }
    unsigned tail = (key_head + key_count) % KEY_QUEUE_SIZE;
    key_queue[tail].pressed = pressed;
    key_queue[tail].key = key;
    key_count++;
}

// Liest alle wartenden Ereignisse; Tasten kommen in die Warteschlange, Zeiger werden zu einem ev_mouse zusammengefasst.
// Zeigerbits des Kernels (links 1, rechts 2, Mitte 4) entsprechen Dooms data1 (Feuer, Strafe, Vorwaerts).
static void drain_events(void)
{
    zehos_event event;
    int turn = 0, changed = 0;
    while (zehos_poll_event(window, &event) == 1)
    {
        switch (event.type)
        {
            case ZEHOS_EV_KEY_DOWN:
            case ZEHOS_EV_KEY_UP:
            {
                int pressed = event.type == ZEHOS_EV_KEY_DOWN;
                unsigned char key = translate(event.code);
                if (key != 0) push_key(pressed, key);
                // Esc (Tastencode 1) oder Fokusverlust geben im Kernel frei.
                if (pressed && event.code == 1) { mouse_captured = 0; mouse_buttons = 0; changed = 1; }
                break;
            }
            case ZEHOS_EV_BUTTON_DOWN:
                // Der erste Klick faengt nur ein und feuert nicht.
                if (!mouse_captured) { mouse_captured = zehos_pointer_capture(window, 1) == 0; break; }
                mouse_buttons |= event.code & 7;
                changed = 1;
                break;
            case ZEHOS_EV_BUTTON_UP:
                mouse_buttons &= ~(event.code & 7);
                changed = 1;
                break;
            case ZEHOS_EV_POINTER_DELTA:
                turn += event.x;
                changed = 1;
                break;
            case ZEHOS_EV_POINTER_MOVE:
                // Nur der Uebergang aus dem Fang braucht ein ev_mouse; freie Bewegungen aendern nichts.
                if (mouse_captured || mouse_buttons) changed = 1;
                mouse_captured = 0;
                mouse_buttons = 0;
                break;
            case ZEHOS_EV_RESET:
                mouse_captured = 0;
                mouse_buttons = 0;
                changed = 1;
                break;
            default:
                break;
        }
    }
    if (!changed) return;
    // Vertikale Bewegung bleibt aus, sonst liefe der Spieler beim Umsehen vor und zurueck.
    event_t ev = { ev_mouse, mouse_buttons, turn * MOUSE_TURN_SCALE, 0, 0 };
    D_PostEvent(&ev);
}

void DG_Init(void)
{
    window = zehos_open("Doom", DOOMGENERIC_RESX, DOOMGENERIC_RESY);
    if (window < 0)
    {
        fprintf(stderr, "doom: Fenster nicht zu oeffnen (%d)\n", -window);
        exit(1);
    }
}

// Bildzeit wie in der Wasm-Fassung (WasmFrameTimes): 1-ms-Histogramm je 60-s-Fenster, Zeile "Bildzeit n=.. min=.. median=..
// p95=.. max=.. ms pausen=0" auf stdout (im Kernel LINUXRUN OUT seriell). Gemessen wird der Abstand zweier Bilder (N5-I).
// Doom zeichnet hoechstens zwei Bilder je Spieltic (35 Hz): Die Abstaende sind zweigipflig, ihr Median ist nur die Grenze
// zwischen den Gipfeln und kein Mass fuer Rechenzeit. Darum zerlegt die Zeile "Anteile" jeden Abstand wie die Wasm-Seite
// (WasmFrameProfile) in app (Rechnen), schlaf (DG_SleepMs) und present (ioctl samt Kopie), je in 0,1-ms-Eimern, und nennt fps.
#define FT_BUCKETS 1000
#define FT_WINDOW_MS 60000u
#define PART_BUCKETS 1000
static unsigned ft_counts[FT_BUCKETS + 1];
static unsigned ft_total, ft_min, ft_max;
static uint32_t ft_last, ft_window;
static int ft_started;

// Ein Anteil: Histogramm in 0,1 ms, Hoechstwert in Mikrosekunden.
struct part { unsigned counts[PART_BUCKETS + 1]; unsigned total; uint64_t max_us; };
static struct part part_app, part_sleep, part_present;
static uint64_t frame_last_us, sleep_us, present_us;

static uint64_t now_us(void)
{
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (uint64_t)now.tv_sec * 1000000u + (uint64_t)now.tv_nsec / 1000u;
}

static void part_add(struct part *p, uint64_t us)
{
    uint64_t bucket = us / 100u;
    p->counts[bucket < PART_BUCKETS ? bucket : PART_BUCKETS]++;
    if (us > p->max_us) p->max_us = us;
    p->total++;
}

// Perzentil als Eimernummer (Zehntel-Millisekunden, Untergrenze des Eimers).
static unsigned part_percentile(const struct part *p, unsigned percent)
{
    unsigned rank = (p->total * percent + 99) / 100, seen = 0;
    for (unsigned b = 0; b <= PART_BUCKETS; b++)
    {
        seen += p->counts[b];
        if (seen >= rank) return b;
    }
    return PART_BUCKETS;
}

static int part_format(char *out, size_t size, const char *name, const struct part *p)
{
    unsigned median = part_percentile(p, 50), p95 = part_percentile(p, 95);
    unsigned max = (unsigned)(p->max_us / 100u);
    return snprintf(out, size, " %s=%u.%u/%u.%u/%u.%u n=%u", name, median / 10, median % 10, p95 / 10, p95 % 10,
                    max / 10, max % 10, p->total);
}

static unsigned ft_percentile(unsigned percent)
{
    unsigned rank = (ft_total * percent + 99) / 100, seen = 0;
    for (unsigned b = 0; b < FT_BUCKETS; b++)
    {
        seen += ft_counts[b];
        if (seen >= rank) return b;
    }
    return ft_max;
}

static void frame_times(void)
{
    uint32_t now = DG_GetTicksMs();
    uint64_t now_fine = now_us();
    if (!ft_started) { ft_started = 1; ft_last = ft_window = now; frame_last_us = now_fine; sleep_us = present_us = 0; return; }
    unsigned interval = now - ft_last;
    ft_last = now;
    ft_counts[interval < FT_BUCKETS ? interval : FT_BUCKETS]++;
    ft_min = ft_total == 0 ? interval : (interval < ft_min ? interval : ft_min);
    if (interval > ft_max) ft_max = interval;
    ft_total++;

    uint64_t span = now_fine - frame_last_us, waited = sleep_us + present_us;
    part_add(&part_app, span > waited ? span - waited : 0);
    part_add(&part_sleep, sleep_us);
    part_add(&part_present, present_us);
    frame_last_us = now_fine;
    sleep_us = present_us = 0;

    if (now - ft_window < FT_WINDOW_MS) return;
    unsigned elapsed = now - ft_window;
    printf("Bildzeit n=%u min=%u median=%u p95=%u max=%u ms pausen=0\n", ft_total, ft_min, ft_percentile(50), ft_percentile(95), ft_max);
    char line[256];
    int used = snprintf(line, sizeof line, "Anteile (ms, median/p95/max)");
    used += part_format(line + used, sizeof line - (size_t)used, "app", &part_app);
    used += part_format(line + used, sizeof line - (size_t)used, "schlaf", &part_sleep);
    part_format(line + used, sizeof line - (size_t)used, "present", &part_present);
    unsigned fps10 = elapsed == 0 ? 0 : (unsigned)((uint64_t)ft_total * 10000u / elapsed);
    printf("%s fps=%u.%u\n", line, fps10 / 10, fps10 % 10);
    fflush(stdout);
    for (unsigned b = 0; b <= FT_BUCKETS; b++) ft_counts[b] = 0;
    ft_total = ft_max = 0;
    ft_window = now;
    part_app = (struct part){0};
    part_sleep = (struct part){0};
    part_present = (struct part){0};
}

void DG_DrawFrame(void)
{
    frame_times();
    uint64_t start = now_us();
    // Ein Signal bricht present ab; dann nachsehen, ob das Fenster geschlossen wurde, sonst erneut senden.
    // Ein anderer Fehler (etwa -EPIPE nach dem Schliessen) beendet die Schleife in main ueber zehos_should_exit.
    while (zehos_present_indexed(window, DG_ScreenBuffer, colors, DOOMGENERIC_RESX, DOOMGENERIC_RESY) == -EINTR
           && !zehos_should_exit(window)) {}
    present_us += now_us() - start;
}

void DG_SleepMs(uint32_t ms)
{
    uint64_t start = now_us();
    struct timespec pause = { ms / 1000, (long)(ms % 1000) * 1000000L };
    nanosleep(&pause, NULL);
    sleep_us += now_us() - start;
}

uint32_t DG_GetTicksMs(void)
{
    struct timespec now;
    clock_gettime(CLOCK_MONOTONIC, &now);
    return (uint32_t)(now.tv_sec * 1000u + now.tv_nsec / 1000000u);
}

int DG_GetKey(int* pressed, unsigned char* key)
{
    if (key_count == 0) drain_events();
    if (key_count == 0) return 0;
    *pressed = key_queue[key_head].pressed;
    *key = key_queue[key_head].key;
    key_head = (key_head + 1) % KEY_QUEUE_SIZE;
    key_count--;
    return 1;
}

void DG_SetWindowTitle(const char* title) { (void)title; }

// I_Quit und I_Error werden per Linker (--wrap) hierher umgeleitet: In doomgeneric beendet I_Quit das Programm nicht,
// und die Originale rufen Exitfunktionen fuer Netz, Ton, ENDOOM, Konfiguration und Demoaufnahme auf, die hier nichts brauchen.
void __wrap_I_Quit(void)
{
    if (window >= 0) zehos_close(window);
    exit(0);
}

void __wrap_I_Error(const char* error, ...)
{
    va_list arguments;
    va_start(arguments, error);
    vfprintf(stderr, error, arguments);
    va_end(arguments);
    fputc('\n', stderr);
    if (window >= 0) zehos_close(window);
    exit(1);
}

// i_system.c startet fuer Fehlerdialoge externe Programme; ZehOS kennt keine solchen Dialoge.
int system(const char* command) { (void)command; return -1; }

int main(void)
{
    // Absoluter Pfad: Die WAD liegt im Paket, nicht im Arbeitsordner.
    char* arguments[] = { "doom", "-iwad", "/usr/share/doom/freedoom1.wad", NULL };
    doomgeneric_Create(3, arguments);
    while (!zehos_should_exit(window)) doomgeneric_Tick();
    zehos_close(window);
    return 0;
}
