/* SPDX-License-Identifier: BSD-2-Clause */
#include "ChromeDownloads.h"
#include <cassert>
#include <limits>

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
}
