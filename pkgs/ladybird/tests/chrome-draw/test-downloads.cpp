/* SPDX-License-Identifier: BSD-2-Clause */
#include "ChromeDownloads.h"
#include <cassert>
#include <cstdio>
#include <cstdlib>
#include <fcntl.h>
#include <limits>
#include <string>
#include <sys/stat.h>
#include <unistd.h>

using ZehOS::Downloads::create_directory;
using ZehOS::Downloads::progress_pixels;

int main()
{
    assert(progress_pixels(340, 5, 10) == 170);
    assert(progress_pixels(340, 0, 10) == 0);
    assert(progress_pixels(340, 99, 10) == 340);
    assert(progress_pixels(340, 1, 0) == 0);
    assert(progress_pixels(0, 1, 2) == 0);
    auto largest = std::numeric_limits<unsigned long long>::max();
    assert(progress_pixels(340, largest - 1, largest) <= 340);

    std::string path("unbenutzt");
    for (auto home : { "", "/", "/home/", "/home/..", "/home/test/../anderes", "relativ" }) {
        assert(create_directory(home, path) == ENOENT);
        assert(path.empty());
    }

    // Die Erfolgs-, Symlink- und ENOTDIR-Fälle brauchen ein Verzeichnis unter /home/ (create_directory verlangt das Präfix).
    // Ohne ein solches HOME werden sie übersprungen, damit der Test nicht im echten Benutzerordner schreibt.
    std::string base(getenv("HOME") ? getenv("HOME") : "");
    if (!base.starts_with("/home/") || base.size() <= 6) {
        puts("test-downloads: HOME nicht unter /home/, Dateisystemfaelle uebersprungen");
        return 0;
    }
    std::string pattern = base + "/.zehos-test-downloads-XXXXXX";
    auto* made = mkdtemp(pattern.data());
    assert(made);
    std::string home(made);
    std::string downloads = home + "/Downloads";

    // Erfolg: Ordner wird mit 0700 angelegt; ein zweiter Aufruf findet ihn vor.
    std::string dir;
    assert(create_directory(home, dir) == 0);
    assert(dir == downloads);
    struct stat st {};
    assert(lstat(downloads.c_str(), &st) == 0 && S_ISDIR(st.st_mode) && (st.st_mode & 0777) == 0700);
    dir.clear();
    assert(create_directory(home, dir) == 0 && dir == downloads);
    rmdir(downloads.c_str());

    // Symlink: Downloads darf kein Link sein, auch nicht auf ein Verzeichnis.
    std::string target = home + "/ziel";
    assert(mkdir(target.c_str(), 0700) == 0);
    assert(symlink(target.c_str(), downloads.c_str()) == 0);
    dir = "unbenutzt";
    assert(create_directory(home, dir) == ENOTDIR);
    assert(dir.empty());
    unlink(downloads.c_str());
    rmdir(target.c_str());

    // ENOTDIR: Downloads ist eine gewöhnliche Datei.
    int fd = open(downloads.c_str(), O_CREAT | O_WRONLY, 0600);
    assert(fd >= 0);
    close(fd);
    dir = "unbenutzt";
    assert(create_directory(home, dir) == ENOTDIR);
    assert(dir.empty());
    unlink(downloads.c_str());
    rmdir(home.c_str());
}
