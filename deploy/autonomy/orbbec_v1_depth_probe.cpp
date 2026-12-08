#include <algorithm>
#include <cstdint>
#include <iostream>
#include <memory>
#include <vector>

#include <libobsensor/hpp/Error.hpp>
#include <libobsensor/hpp/Frame.hpp>
#include <libobsensor/hpp/Pipeline.hpp>

int main() try {
    std::cerr << "stage=device_open\n";
    ob::Pipeline pipeline;
    auto config = std::make_shared<ob::Config>();
    config->enableVideoStream(OB_STREAM_DEPTH, OB_WIDTH_ANY, OB_HEIGHT_ANY,
                              OB_FPS_ANY, OB_FORMAT_Y16);

    std::cerr << "stage=depth_start\n";
    pipeline.start(config);
    std::cerr << "stage=wait_for_depth_frame\n";
    unsigned valid = 0;
    for (unsigned i = 0; i < 18 && valid < 8; ++i) {
        auto frames = pipeline.waitForFrames(800);
        auto frame = frames ? frames->depthFrame() : nullptr;
        if (!frame || frame->format() != OB_FORMAT_Y16) {
            continue;
        }
        const auto width = frame->width();
        const auto height = frame->height();
        if (!width || !height || frame->dataSize() != uint64_t(width) * height * 2) {
            std::cerr << "Unexpected depth frame layout\n";
            continue;
        }
        const auto* data = reinterpret_cast<const uint16_t*>(frame->data());
        std::vector<uint16_t> pixels;
        for (auto y = height * 3 / 8; y < height * 5 / 8; ++y) {
            for (auto x = width * 3 / 8; x < width * 5 / 8; ++x) {
                const auto value = data[y * width + x];
                if (value) pixels.push_back(value);
            }
        }
        if (pixels.empty()) {
            std::cout << "frame=" << frame->index() << " center=no_depth\n";
            continue;
        }
        auto median = pixels.begin() + pixels.size() / 2;
        std::nth_element(pixels.begin(), median, pixels.end());
        const auto scale = frame->getValueScale();
        std::cout << "frame=" << frame->index() << " size=" << width << 'x' << height
                  << " raw_y16=" << *median << " sdk_scale=" << scale
                  << " sdk_center_mm=" << *median * scale << std::endl;
        ++valid;
    }
    pipeline.stop();
    std::cout << "Frames with nonzero center depth: " << valid << '\n';
    return valid >= 8 ? 0 : 1;
} catch (const ob::Error& error) {
    std::cerr << error.getName() << ": " << error.getMessage() << '\n';
    return 1;
}
