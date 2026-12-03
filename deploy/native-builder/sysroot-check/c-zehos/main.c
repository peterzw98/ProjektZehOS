/* N3-D-Abnahme libzehos: linkt gegen libzehos.so.1 des Sysroots. Ohne /dev/zehos (Image, Host) muss zehos_open
 * -ENOENT liefern; das belegt Laden, Symbolbindung und Fehlerweg ohne Geraet. */
#include <errno.h>
#include <stdio.h>
#include <zehos/zehos.h>

int main(void)
{
    int fd = zehos_open("sysroot-check", 320, 200);
    printf("zehos_open ohne Geraet: %d\n", fd);
    return fd == -ENOENT ? 0 : 1;
}
