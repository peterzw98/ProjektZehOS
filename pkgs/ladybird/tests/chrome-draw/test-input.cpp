/* SPDX-License-Identifier: BSD-2-Clause */
// #1029: Eingabepuffer des Frontends (InputBatch.h aus ui-zehos-20-eingabe-rueckstau.patch). Bildet Worker und Hauptthread wie in
// main.cpp nach (collect_input/take_input) und prueft, dass ein stehender Hauptthread keine Eingabe mehr verwirft.
#include "InputBatch.h"
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <optional>
#include <utility>
#include <random>
#include <string>
#include <vector>

namespace {

struct Size {
    int width;
    int height;
};

using Batch = ZehOS::Input::Batch<Size>;

int failures = 0;

void check(bool ok, char const* what)
{
    if (!ok) {
        std::printf("FEHLER: %s\n", what);
        ++failures;
    }
}

// Kernel-Fach von /dev/zehos (LinuxZehosDevice, 1024 Ereignisse); hier absichtlich ohne Grenze, damit nur das Frontend Ereignisse
// verlieren kann. Der Test belegt also nicht, dass bei sehr langem Stillstand nichts verloren geht: dann verwirft der Kernel
// still das aelteste Ereignis (Grenze in InputBatch.h, room()).
struct Kernel {
    std::deque<zehos_event> queue;

    int poll(zehos_event* event)
    {
        if (queue.empty())
            return 0;
        *event = queue.front();
        queue.pop_front();
        return 1;
    }
};

// Worker-Durchlauf wie Presentation::collect_input: lokal sammeln, dann an m_input anhaengen. Der Zeigerfilter
// (discard_pointer_down, verwirft BUTTON_DOWN bei alten Kerneln) ist nicht nachgebildet; er laesst nur weg und kann den Puffer
// deshalb nicht ueber room() hinaus fuellen. overflow zaehlt, wie oft append auf einen vollen Puffer traf (das verwirft alles
// Gesammelte), im lokalen wie im gemeinsamen Puffer.
void collect(Kernel& kernel, Batch& pending, size_t limit, int& overflow)
{
    Batch input;
    // poll_into haengt jedes gelieferte Ereignis sofort an input an; ist input in diesem Moment voll, laeuft es ueber.
    int result = ZehOS::Input::poll_into(input, limit, [&](zehos_event* event) {
        int polled = kernel.poll(event);
        overflow += polled > 0 && input.size == Batch::capacity;
        return polled;
    });
    check(result == 0, "poll_into ohne Fehler");
    for (size_t i = 0; i < input.size; ++i) {
        overflow += pending.size == Batch::capacity;
        pending.append(input.events[i]);
    }
}

std::vector<zehos_event> take(Batch& pending)
{
    std::vector<zehos_event> out(pending.events.begin(), pending.events.begin() + static_cast<long>(pending.size));
    pending.size = 0;
    pending.viewport.reset();
    pending.confirmed_frame.reset();
    pending.fullscreen.reset();
    return out;
}

// Strg+T und dann eine Adresse mit Enter, wie der Kernel sie meldet: je Zeichen KEY_DOWN, TEXT, KEY_UP (Scancodes hier ohne Belang).
std::vector<zehos_event> typing(std::string const& text)
{
    std::vector<zehos_event> out { { ZEHOS_EV_KEY_DOWN, 29, 0, 0 }, { ZEHOS_EV_KEY_DOWN, 20, 0, 0 }, { ZEHOS_EV_KEY_UP, 20, 0, 0 },
        { ZEHOS_EV_KEY_UP, 29, 0, 0 } };
    for (char c : text) {
        out.push_back({ ZEHOS_EV_KEY_DOWN, 30, 0, 0 });
        out.push_back({ ZEHOS_EV_TEXT, static_cast<unsigned char>(c), 0, 0 });
        out.push_back({ ZEHOS_EV_KEY_UP, 30, 0, 0 });
    }
    out.push_back({ ZEHOS_EV_KEY_DOWN, 28, 0, 0 });
    out.push_back({ ZEHOS_EV_KEY_UP, 28, 0, 0 });
    return out;
}

bool same(std::vector<zehos_event> const& a, std::vector<zehos_event> const& b)
{
    if (a.size() != b.size())
        return false;
    for (size_t i = 0; i < a.size(); ++i) {
        if (a[i].type != b[i].type || a[i].code != b[i].code || a[i].x != b[i].x || a[i].y != b[i].y)
            return false;
    }
    return true;
}

// Hauptthread steht, waehrend der Worker 20 Durchlaeufe macht (etwa posix_spawn des WebContent fuer den neuen Tab); danach
// laufen beide wieder abwechselnd. Liefert, was der Hauptthread insgesamt bekommt.
std::vector<zehos_event> stalled_run(std::vector<zehos_event> const& typed, bool limit_to_room, int& overflow)
{
    Kernel kernel;
    kernel.queue.assign(typed.begin(), typed.end());
    Batch pending;
    for (int i = 0; i < 20; ++i)
        collect(kernel, pending, limit_to_room ? pending.room() : Batch::capacity, overflow);
    std::vector<zehos_event> got;
    for (int i = 0; i < 20; ++i) {
        auto part = take(pending);
        got.insert(got.end(), part.begin(), part.end());
        collect(kernel, pending, limit_to_room ? pending.room() : Batch::capacity, overflow);
    }
    auto part = take(pending);
    got.insert(got.end(), part.begin(), part.end());
    return got;
}

void test_room()
{
    Batch batch;
    check(batch.room() == Batch::capacity - Batch::reset_reserve, "leerer Puffer: Platz bis auf die Reserve");
    for (int i = 0; i < 126; ++i)
        batch.append({ ZEHOS_EV_KEY_DOWN, 30, 0, 0 });
    check(batch.room() == 0, "126 Ereignisse: kein Platz mehr");
    batch.append({ ZEHOS_EV_KEY_DOWN, 30, 0, 0 });
    check(batch.room() == 0, "127 Ereignisse: kein Platz (kein Unterlauf)");
    batch.append({ ZEHOS_EV_RESET, 0, 0, 0 });
    check(batch.size == 1 && batch.room() == Batch::capacity - 3, "Reset ohne Bildbestaetigung: ein Eintrag");
}

void test_poll_into_limit_and_error()
{
    Kernel kernel;
    for (int i = 0; i < 10; ++i)
        kernel.queue.push_back({ ZEHOS_EV_KEY_DOWN, i, 0, 0 });
    Batch batch;
    check(ZehOS::Input::poll_into(batch, 4, [&](zehos_event* event) { return kernel.poll(event); }) == 0, "poll_into 0");
    check(batch.size == 4 && kernel.queue.size() == 6, "poll_into liest hoechstens limit Ereignisse, der Rest bleibt im Kernel");
    check(ZehOS::Input::poll_into(batch, 0, [&](zehos_event* event) { return kernel.poll(event); }) == 0 && batch.size == 4,
        "limit 0 liest nichts");
    int calls = 0;
    check(ZehOS::Input::poll_into(batch, 8, [&](zehos_event*) { return ++calls == 2 ? -9 : 1; }) == -9, "Fehler von poll durchgereicht");
}

void test_stalled_main_thread()
{
    // 44 Zeichen: 4 + 44 * 3 + 2 = 138 Ereignisse, mehr als die 128 des Frontend-Puffers.
    auto typed = typing("http://10.0.2.2:18081/seiten/lang/seite-3.html");
    check(typed.size() > Batch::capacity, "Probe: mehr Ereignisse als der Puffer fasst");

    int old_overflow = 0;
    auto old_got = stalled_run(typed, false, old_overflow);
    // Stand vor #1029 (immer bis zu 128 lesen): der Puffer laeuft ueber, die Adresse ist weg.
    check(old_overflow > 0, "alter Ablauf: Ueberlauf nachgestellt");
    check(!same(old_got, typed), "alter Ablauf: Eingabe geht verloren");
    check(!old_got.empty() && old_got.front().type == ZEHOS_EV_RESET, "alter Ablauf: Hauptthread sieht nur einen Reset und den Rest");

    int overflow = 0;
    auto got = stalled_run(typed, true, overflow);
    check(overflow == 0, "neuer Ablauf: kein Ueberlauf");
    check(same(got, typed), "neuer Ablauf: alle Ereignisse in Reihenfolge");
}

// Vergleichsmodell: dieselben Regeln wie Batch::append, aber ohne Platzgrenze. Was der Hauptthread hiermit bekaeme, ist die
// Eingabe ohne jeden Kapazitaetsverlust, einschliesslich der gewollten Verwerfung durch einen Reset aus dem Kernel.
struct Unbounded {
    std::vector<zehos_event> events;
    std::optional<zehos_event> confirmed_frame;

    void append(zehos_event event)
    {
        if (event.type == ZEHOS_EV_FULLSCREEN || event.type == ZEHOS_EV_RESIZE)
            return;
        if (event.type == ZEHOS_EV_RESET) {
            events.clear();
            if (confirmed_frame.has_value())
                events.push_back(*confirmed_frame);
            events.push_back({ ZEHOS_EV_RESET, 0, 0, 0 });
            return;
        }
        if (event.type == ZEHOS_EV_FRAME)
            confirmed_frame = event;
        events.push_back(event);
    }
};

// Zufaellige Folgen mit Reset, Bildbestaetigung, Groesse und Vollbild bei zufaellig stehendem Hauptthread. Der Takt (wie viele
// Ereignisse jeder Worker-Durchlauf las, wann der Hauptthread abholte) wird aufgezeichnet und mit dem Vergleichsmodell wiederholt:
// Der Hauptthread muss genau dasselbe bekommen, auch bei Folgen mit Reset.
void test_random()
{
    std::mt19937 random(1029);
    for (int round = 0; round < 2000; ++round) {
        std::vector<zehos_event> stream;
        int count = static_cast<int>(random() % 700);
        for (int i = 0; i < count; ++i) {
            auto pick = random() % 100;
            int type = pick < 3 ? ZEHOS_EV_RESET : pick < 8 ? ZEHOS_EV_FRAME : pick < 10 ? ZEHOS_EV_RESIZE : pick < 11 ? ZEHOS_EV_FULLSCREEN
                : pick < 40 ? ZEHOS_EV_POINTER_MOVE : pick < 70 ? ZEHOS_EV_KEY_DOWN : ZEHOS_EV_TEXT;
            stream.push_back({ type, i + 1, 800, 600 });
        }

        Kernel kernel;
        kernel.queue.assign(stream.begin(), stream.end());
        Batch pending;
        int overflow = 0;
        std::vector<zehos_event> got;
        std::vector<std::pair<size_t, bool>> schedule; // je Durchlauf: gelesene Ereignisse, ob der Hauptthread danach abholte
        while (!kernel.queue.empty() || pending.size) {
            size_t before = kernel.queue.size();
            collect(kernel, pending, pending.room(), overflow);
            bool took = random() % 4 == 0;
            schedule.push_back({ before - kernel.queue.size(), took });
            if (took) {
                auto part = take(pending);
                got.insert(got.end(), part.begin(), part.end());
            }
        }
        check(overflow == 0, "Zufall: kein Ueberlauf");

        Unbounded model_pending;
        std::vector<zehos_event> expected;
        size_t next = 0;
        for (auto [read, took] : schedule) {
            Unbounded model_input;
            for (size_t i = 0; i < read; ++i)
                model_input.append(stream[next++]);
            for (auto const& event : model_input.events)
                model_pending.append(event);
            if (took) {
                expected.insert(expected.end(), model_pending.events.begin(), model_pending.events.end());
                model_pending.events.clear();
                model_pending.confirmed_frame.reset();
            }
        }
        check(next == stream.size(), "Zufall: der Worker hat alles gelesen");
        check(same(got, expected), "Zufall: Hauptthread bekommt dasselbe wie ohne Platzgrenze");

        // Ohne Reset aus dem Kernel kommt zudem jedes Ereignis (ausser Groesse und Vollbild) genau einmal in Reihenfolge an.
        bool has_reset = false;
        for (auto const& event : stream)
            has_reset |= event.type == ZEHOS_EV_RESET;
        if (!has_reset) {
            std::vector<zehos_event> all;
            for (auto const& event : stream) {
                if (event.type != ZEHOS_EV_RESIZE && event.type != ZEHOS_EV_FULLSCREEN)
                    all.push_back(event);
            }
            check(same(got, all), "Zufall ohne Reset: alle Ereignisse in Reihenfolge");
        }
        if (failures)
            return;
    }
}

}

int main()
{
    test_room();
    test_poll_into_limit_and_error();
    test_stalled_main_thread();
    test_random();
    if (failures) {
        std::printf("test-input: %d Fehler\n", failures);
        return 1;
    }
    std::printf("test-input: ok\n");
    return 0;
}
