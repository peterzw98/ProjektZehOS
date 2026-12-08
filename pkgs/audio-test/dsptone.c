/* AUD-4: spielt eine Sekunde Sinus 660 Hz ueber /dev/dsp (OSS), 22050 Hz Mono s16; Gastprobe fuer test-audio-guest.py. */
#include <fcntl.h>
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <sys/ioctl.h>
#include <sys/wait.h>
#include <unistd.h>

/* Nummern wie sys/soundcard.h (x86-64): SNDCTL_DSP_SYNC, SPEED, SETFMT, CHANNELS. */
#define DSP_SYNC 0x5001u
#define DSP_SPEED 0xC0045002u
#define DSP_SETFMT 0xC0045005u
#define DSP_CHANNELS 0xC0045006u
#define AFMT_S16_LE 0x10

/* Ohne Argument spielt ein Prozess; "dsptone 2" forkt, Eltern und Kind spielen gleichzeitig (je ein eigenes open). */
int main(int argc, char **argv)
{
    int child = 0;
    if (argc > 1 && atoi(argv[1]) == 2) {
        child = fork();
        if (child < 0) { perror("dsptone fork"); return 1; }
    }
    int fd = open("/dev/dsp", O_WRONLY);
    if (fd < 0) { perror("dsptone open"); return 1; }
    int fmt = AFMT_S16_LE, channels = 1, rate = 22050;
    if (ioctl(fd, DSP_SETFMT, &fmt) < 0 || ioctl(fd, DSP_CHANNELS, &channels) < 0 || ioctl(fd, DSP_SPEED, &rate) < 0) {
        perror("dsptone ioctl");
        return 1;
    }
    static int16_t buf[22050];
    for (int i = 0; i < rate; i++)
        buf[i] = (int16_t)(8000 * sin(2 * 3.14159265358979 * 660 * i / rate));
    const char *p = (const char *)buf;
    size_t left = sizeof buf;
    while (left > 0) {
        ssize_t n = write(fd, p, left);
        if (n <= 0) { perror("dsptone write"); return 1; }
        p += n;
        left -= (size_t)n;
    }
    if (ioctl(fd, DSP_SYNC, 0) < 0) { perror("dsptone sync"); return 1; }
    close(fd);
    if (child > 0) { int st = 0; waitpid(child, &st, 0); if (!WIFEXITED(st) || WEXITSTATUS(st) != 0) return 1; }
    puts("dsptone fertig");
    return 0;
}
