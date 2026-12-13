// #1173: PlaneScaler (ui-zehos-22) gegen eine Rechnung mit double; Groessen, Streifen, Raender und Lage des Bilds zufaellig, fester Startwert.
// Die Pruefsumme steht fest, damit ein Bau mit und ohne SSSE3 dieselben Bytes liefern muss.
#include "PlaneScaler.h"

#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <random>

int main()
{
    std::mt19937 random(1173);
    auto between = [&](int low, int high) { return low + static_cast<int>(random() % static_cast<unsigned>(high - low + 1)); };
    int worst = 0;
    unsigned checksum = 0;
    for (int round = 0; round < 1500; ++round) {
        int source_width = between(1, 200), source_height = between(1, 60), width = between(1, 300), height = between(1, 90);
        auto source_stride = static_cast<size_t>(source_width + between(0, 9)), stride = static_cast<size_t>(width + between(0, 9));
        // Die letzte Zeile endet ohne Fuellbytes: Ein Zugriff dahinter faellt mit -fsanitize=address auf.
        std::vector<uint8_t> source(source_stride * static_cast<size_t>(source_height - 1) + static_cast<size_t>(source_width));
        std::vector<uint8_t> target(stride * static_cast<size_t>(height - 1) + static_cast<size_t>(width), 0xAA);
        for (auto& value : source)
            value = static_cast<uint8_t>(round % 3 ? random() : (random() & 1 ? 255 : 0));
        double x = 0, y = 0, w = width, h = height;
        if (round % 2 == 0) {
            x = between(0, 99) / 100.0;
            y = between(0, 99) / 100.0;
            w = std::max(0.3, width - x - between(0, 99) / 100.0);
            h = std::max(0.3, height - y - between(0, 99) / 100.0);
        }
        Gfx::PlaneScaler::Axis horizontal { source_width / w, -x * source_width / w }, vertical { source_height / h, -y * source_height / h };
        Gfx::PlaneScaler scaler(source_width, source_height, width, horizontal, vertical);
        for (int row = 0; row < height; row += 32)
            scaler.scale_rows(source.data(), source_stride, target.data() + static_cast<size_t>(row) * stride, stride, row, std::min(32, height - row));

        for (int ty = 0; ty < height; ++ty) {
            for (int tx = 0; tx < width; ++tx) {
                double px = std::clamp((tx + 0.5) * horizontal.step + horizontal.offset - 0.5, 0.0, source_width - 1.0);
                double py = std::clamp((ty + 0.5) * vertical.step + vertical.offset - 0.5, 0.0, source_height - 1.0);
                int x0 = static_cast<int>(px), y0 = static_cast<int>(py);
                int x1 = std::min(x0 + 1, source_width - 1), y1 = std::min(y0 + 1, source_height - 1);
                auto at = [&](int sx, int sy) { return static_cast<double>(source[static_cast<size_t>(sy) * source_stride + static_cast<size_t>(sx)]); };
                double a = px - x0, b = py - y0;
                double expected = (at(x0, y0) * (1 - a) + at(x1, y0) * a) * (1 - b) + (at(x0, y1) * (1 - a) + at(x1, y1) * a) * b;
                auto actual = target[static_cast<size_t>(ty) * stride + static_cast<size_t>(tx)];
                worst = std::max(worst, static_cast<int>(std::ceil(std::fabs(expected - actual) - 0.5)));
                checksum = checksum * 31 + actual;
            }
            for (size_t tx = static_cast<size_t>(width); ty + 1 < height && tx < stride; ++tx) {
                if (target[static_cast<size_t>(ty) * stride + tx] != 0xAA) {
                    std::puts("plane-scaler: schreibt hinter das Zeilenende");
                    return 1;
                }
            }
        }
    }
    std::printf("plane-scaler: groesste Abweichung %d, Pruefsumme %08x\n", worst, checksum);
    return worst <= 2 && checksum == 0x3411a5c3u ? 0 : 1;
}
