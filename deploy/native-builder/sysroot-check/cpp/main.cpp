// Prueft Ausnahmen, iostream, Threads und Container gegen libstdc++/libgcc_s aus dem Sysroot.
#include <iostream>
#include <map>
#include <stdexcept>
#include <string>
#include <thread>

int main()
{
    std::map<std::string, int> werte{{"eins", 1}, {"zwei", 2}};
    int summe = 0;
    std::thread arbeiter([&] { for (auto const& [name, wert] : werte) summe += wert; });
    arbeiter.join();
    try {
        throw std::runtime_error("ausnahme");
    } catch (std::exception const& fehler) {
        std::cout << "sysroot-check-cpp ok " << summe << ' ' << fehler.what() << '\n';
    }
    return summe == 3 ? 0 : 1;
}
