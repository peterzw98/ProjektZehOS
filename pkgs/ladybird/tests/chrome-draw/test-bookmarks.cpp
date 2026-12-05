/* SPDX-License-Identifier: BSD-2-Clause */
#include "ChromeBookmarks.h"
#include <cassert>
#include <chrono>
#include <filesystem>
#include <fstream>

using ZehOS::Bookmarks::Result;
using ZehOS::Bookmarks::Store;

int main()
{
    char directory[] = "/tmp/zehos-bookmarks-test.XXXXXX";
    assert(mkdtemp(directory));
    auto profile = std::filesystem::path(directory) / ".ladybird";
    auto file = profile / "lesezeichen.tsv";
    constexpr char url[] = "https://example.test/";
    {
        Store store(directory);
        assert(store.load() == Result::Ok);
        assert(store.toggle("Titel\tmit\nZeilenumbruch", url) == Result::Ok);
        assert(store.entries().size() == 1);
        assert(store.entries()[0].title == "Titel mit Zeilenumbruch");
    }
    {
        Store store(directory);
        assert(store.load() == Result::Ok);
        assert(store.contains(url));
        assert(store.toggle("nicht verwendet", url) == Result::Ok);
        assert(store.entries().empty());
        assert(store.load() == Result::Ok);
        assert(store.entries().empty());
    }
    {
        std::ofstream(file) << "Gueltig\thttps://example.test/\nKaputte Zeile\n";
        Store store(directory);
        assert(store.load() == Result::Invalid);
        assert(store.entries().empty());
        assert(store.toggle("Titel", url) == Result::ReadOnly);
        assert(store.entries().empty());
        std::ifstream original(file);
        std::string first_line;
        std::getline(original, first_line);
        assert(first_line == "Gueltig\thttps://example.test/");
    }
    {
        std::filesystem::remove(file);
        Store store(directory);
        assert(store.load() == Result::Ok);
        assert(std::filesystem::create_directory(file));
        assert(store.toggle("Titel", url) == Result::IoError);
        assert(store.entries().empty());
        assert(std::filesystem::is_empty(file));
    }
    {
        std::filesystem::remove(file);
        Store first(directory);
        Store second(directory);
        assert(first.load() == Result::Ok);
        assert(second.load() == Result::Ok);
        auto lock = profile / "lesezeichen.lock";
        assert(std::filesystem::create_directory(lock));
        assert(first.toggle("Erster", url) == Result::Busy);
        std::filesystem::last_write_time(lock, std::filesystem::file_time_type::clock::now() - std::chrono::seconds(120));
        assert(first.toggle("Erster", url) == Result::Ok);
        assert(!std::filesystem::exists(lock));
        assert(second.toggle("Zweiter", "https://example.test/zwei") == Result::Ok);
        assert(second.entries().size() == 2);
        assert(second.contains(url));
        auto orphan = profile / "lesezeichen.tsv.aB1234";
        auto unrelated = profile / "lesezeichen.tsv.unrelated";
        std::ofstream(orphan) << "unvollstaendig";
        std::ofstream(unrelated) << "behalten";
        int guard = open((profile / "lesezeichen.guard").c_str(), O_RDONLY);
        assert(guard >= 0);
        assert(flock(guard, LOCK_EX | LOCK_NB) == 0);
        assert(second.load() == Result::Ok);
        assert(std::filesystem::exists(orphan));
        assert(second.toggle("Titel", url) == Result::Busy);
        assert(close(guard) == 0);
        assert(std::filesystem::create_directory(lock));
        timespec zero[2] {};
        assert(utimensat(AT_FDCWD, lock.c_str(), zero, 0) == 0);
        assert(second.load() == Result::Ok);
        assert(!std::filesystem::exists(orphan));
        assert(!std::filesystem::exists(lock));
        assert(std::filesystem::exists(unrelated));
    }
    {
        std::filesystem::remove(file);
        Store store(directory, [](std::string_view, std::string_view candidate) {
            return candidate != "https://[kaputt/";
        });
        assert(store.load() == Result::Ok);
        std::string const damaged = "Extern\thttps://[kaputt/";
        std::ofstream(file) << damaged << '\n';
        assert(store.toggle("Titel", url) == Result::Invalid);
        assert(store.entries().empty());
        std::ifstream original(file);
        std::string first_line;
        std::getline(original, first_line);
        assert(first_line == damaged);
    }
    {
        Store store("");
        assert(store.load() == Result::ReadOnly);
        assert(!store.entries().empty());
        assert(store.toggle("Titel", url) == Result::ReadOnly);
    }
    std::filesystem::remove_all(directory);
}
