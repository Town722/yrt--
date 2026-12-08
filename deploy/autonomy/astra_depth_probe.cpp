#include <OpenNI.h>

#include <algorithm>
#include <cstdint>
#include <iostream>
#include <vector>

int main() {
    std::cerr << "stage=openni_initialize\n";
    if (openni::OpenNI::initialize() != openni::STATUS_OK) {
        std::cerr << openni::OpenNI::getExtendedError() << '\n';
        return 1;
    }

    int result = 1;
    {
        openni::Device device;
        openni::VideoStream depth;
        std::cerr << "stage=device_open\n";
        auto status = device.open(openni::ANY_DEVICE);
        if (status == openni::STATUS_OK) {
            std::cerr << "stage=depth_create\n";
            status = depth.create(device, openni::SENSOR_DEPTH);
        }
        if (status == openni::STATUS_OK) {
            std::cerr << "stage=depth_start\n";
            status = depth.start();
        }
        if (status != openni::STATUS_OK) {
            std::cerr << openni::OpenNI::getExtendedError() << '\n';
        } else {
            std::cerr << "stage=wait_for_depth_frame\n";
            openni::VideoStream* streams[] = {&depth};
            unsigned valid_frames = 0;
            for (int sample = 0; sample < 12; ++sample) {
                int ready = -1;
                if (openni::OpenNI::waitForAnyStream(streams, 1, &ready, 1500) != openni::STATUS_OK) {
                    std::cerr << "Timed out waiting for a depth frame\n";
                    break;
                }
                openni::VideoFrameRef frame;
                if (depth.readFrame(&frame) != openni::STATUS_OK || !frame.isValid()) {
                    std::cerr << "Unable to read a valid depth frame\n";
                    break;
                }
                const auto format = frame.getVideoMode().getPixelFormat();
                if (format != openni::PIXEL_FORMAT_DEPTH_1_MM &&
                    format != openni::PIXEL_FORMAT_DEPTH_100_UM) {
                    std::cerr << "Unsupported depth pixel format: " << format << '\n';
                    break;
                }
                const int width = frame.getWidth();
                const int height = frame.getHeight();
                const auto* bytes = static_cast<const char*>(frame.getData());
                const int stride = frame.getStrideInBytes();
                std::vector<std::uint16_t> values;
                unsigned pixels = 0;
                for (int y = height * 3 / 8; y < height * 5 / 8; ++y) {
                    const auto* row = reinterpret_cast<const std::uint16_t*>(bytes + y * stride);
                    for (int x = width * 3 / 8; x < width * 5 / 8; ++x) {
                        ++pixels;
                        if (row[x] != 0) {
                            values.push_back(row[x]);
                        }
                    }
                }
                if (values.empty()) {
                    std::cout << "frame=" << frame.getFrameIndex() << " center=no_depth\n";
                    continue;
                }
                auto middle = values.begin() + values.size() / 2;
                std::nth_element(values.begin(), middle, values.end());
                const double mm = *middle * (format == openni::PIXEL_FORMAT_DEPTH_1_MM ? 1.0 : 0.1);
                std::cout << "frame=" << frame.getFrameIndex()
                          << " timestamp_us=" << frame.getTimestamp()
                          << " size=" << width << 'x' << height
                          << " center_mm=" << mm
                          << " valid_pct=" << 100.0 * values.size() / pixels << '\n';
                ++valid_frames;
            }
            depth.stop();
            if (valid_frames == 12) {
                result = 0;
            }
        }
    }
    openni::OpenNI::shutdown();
    return result;
}
