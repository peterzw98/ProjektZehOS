/* SPDX-License-Identifier: BSD-2-Clause */
#include "ChromeTabs.h"
#include <cassert>

using ZehOS::Tabs::Layout;

int main()
{
    Layout three(800, 3, 0);
    assert(three.visible_count() == 3);
    auto first = three.tab_rect(0);
    assert(first.x == 8 && first.y == 4 && first.w == 180 && first.h == 32);
    assert(three.add_rect().x == 560 && three.overflow_rect().w == 0);
    assert(three.close_rect(0).right() < first.right());

    Layout seven(800, 7, 6);
    assert(seven.visible_count() == 7);
    assert(seven.overflow_rect().w == 0);
    assert(seven.tab_rect(6).w >= 96);

    Layout eight(800, 8, 7);
    assert(eight.visible_count() == 7 && eight.tab_rect(6).w == 96);
    assert(eight.tab_index(6) == 7);
    assert(eight.add_rect().x == 724 && eight.overflow_rect().x == 760);
    assert(eight.tab_rect(6).right() < eight.add_rect().x);

    Layout narrow(400, 8, 7);
    auto last = narrow.visible_count() - 1;
    assert(narrow.tab_index(last) == 7);
    assert(narrow.tab_rect(last).right() < narrow.add_rect().x);

    Layout very_narrow(140, 8, 7);
    assert(very_narrow.visible_count() == 1 && very_narrow.tab_index(0) == 7);
    assert(very_narrow.tab_rect(0).right() < very_narrow.add_rect().x);

    Layout tight(132, 8, 7);
    assert(tight.initial_rect(0).w == 0);

    Layout initial_fits(151, 8, 7);
    auto initial = initial_fits.initial_rect(0);
    assert(initial.w == 18 && initial.right() + 4 <= initial_fits.close_rect(0).x);
}
