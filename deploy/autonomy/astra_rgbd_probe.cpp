#include <OpenNI.h>

#include <algorithm>
#include <chrono>
#include <cstring>
#include <fstream>
#include <iostream>
#include <vector>

using namespace openni;

static bool checked(Status status, const char* stage) {
    if (status == STATUS_OK) return true;
    std::cerr << stage << ": " << OpenNI::getExtendedError() << '\n';
    return false;
}

static bool set_mode(Device& device, VideoStream& stream,
                     SensorType sensor, PixelFormat format) {
    auto info = device.getSensorInfo(sensor);
    if (info != nullptr) {
        const auto& modes = info->getSupportedVideoModes();
        for (int i = 0; i < modes.getSize(); ++i) {
            const auto& mode = modes[i];
            if (mode.getPixelFormat() == format && mode.getResolutionX() == 640 &&
                mode.getResolutionY() == 480 && mode.getFps() == 30) {
                return checked(stream.setVideoMode(mode), "set_video_mode");
            }
        }
    }
    std::cerr << "Missing 640x480/30 sensor mode " << sensor << " format " << format << '\n';
    return false;
}

static bool save_depth(const VideoFrameRef& depth, const char* depth_path) {
    const int width = depth.getWidth(), height = depth.getHeight();
    if (width != 640 || height != 480 ||
        depth.getStrideInBytes() < 2 * width || !depth.getData() ||
        depth.getDataSize() < (height - 1) * depth.getStrideInBytes() + 2 * width ||
        depth.getVideoMode().getPixelFormat() != PIXEL_FORMAT_DEPTH_1_MM) {
        std::cerr << "Unexpected depth frame geometry or format\n";
        return false;
    }
    std::ofstream distance(depth_path, std::ios::binary);
    distance << "P5\n" << width << ' ' << height << "\n65535\n";
    const auto* depth_data = static_cast<const char*>(depth.getData());
    std::vector<char> row(width * 2);
    unsigned valid = 0;
    for (int y = 0; y < height; ++y) {
        const auto* pixels = reinterpret_cast<const DepthPixel*>(
            depth_data + y * depth.getStrideInBytes());
        for (int x = 0; x < width; ++x) {
            const auto mm = pixels[x];
            if (mm != 0) ++valid;
            row[2 * x] = static_cast<char>(mm >> 8);
            row[2 * x + 1] = static_cast<char>(mm & 255);
        }
        distance.write(row.data(), row.size());
    }
    distance.close();
    std::cout << "depth_valid_pixels=" << valid << '/' << width * height << '\n';
    return distance.good() && valid != 0;
}

static bool save_color(const VideoFrameRef& rgb, const char* rgb_path) {
    const int width = rgb.getWidth(), height = rgb.getHeight();
    if (width != 640 || height != 480 || !rgb.getData() ||
        rgb.getStrideInBytes() < 3 * width ||
        rgb.getDataSize() < (height - 1) * rgb.getStrideInBytes() + 3 * width ||
        rgb.getVideoMode().getPixelFormat() != PIXEL_FORMAT_RGB888) {
        std::cerr << "Unexpected color frame geometry or format\n";
        return false;
    }
    std::ofstream output(rgb_path, std::ios::binary);
    output << "P6\n" << width << ' ' << height << "\n255\n";
    const auto* data = static_cast<const char*>(rgb.getData());
    for (int y = 0; y < height; ++y) {
        output.write(data + y * rgb.getStrideInBytes(), width * 3);
    }
    output.close();
    return output.good();
}

static bool collect_depth(const char* depth_path) {
    Device device;
    VideoStream depth;
    if (!checked(device.open(ANY_DEVICE), "open_device") ||
        !checked(depth.create(device, SENSOR_DEPTH), "create_depth") ||
        !set_mode(device, depth, SENSOR_DEPTH, PIXEL_FORMAT_DEPTH_1_MM) ||
        !checked(device.setImageRegistrationMode(IMAGE_REGISTRATION_DEPTH_TO_COLOR),
                 "set_registration") ||
        device.getImageRegistrationMode() != IMAGE_REGISTRATION_DEPTH_TO_COLOR ||
        !checked(depth.start(), "start_depth")) return false;
    std::cout << "depth_to_color_enabled=1\n";
    VideoStream* streams[] = {&depth};
    VideoFrameRef frame;
    for (int sample = 0; sample < 30; ++sample) {
        int ready = -1;
        if (!checked(OpenNI::waitForAnyStream(streams, 1, &ready, 700), "wait_depth") ||
            !checked(depth.readFrame(&frame), "read_depth") || !frame.isValid()) return false;
    }
    return save_depth(frame, depth_path);
}

static bool collect(const char* rgb_path, const char* depth_path) {
    Device device;
    VideoStream rgb, depth;
    if (!checked(device.open(ANY_DEVICE), "open_device") ||
        !checked(rgb.create(device, SENSOR_COLOR), "create_color") ||
        !checked(depth.create(device, SENSOR_DEPTH), "create_depth") ||
        !set_mode(device, rgb, SENSOR_COLOR, PIXEL_FORMAT_RGB888) ||
        !set_mode(device, depth, SENSOR_DEPTH, PIXEL_FORMAT_DEPTH_1_MM) ||
        !checked(device.setImageRegistrationMode(IMAGE_REGISTRATION_DEPTH_TO_COLOR),
                 "set_registration") ||
        device.getImageRegistrationMode() != IMAGE_REGISTRATION_DEPTH_TO_COLOR) {
        return false;
    }
    std::cout << "depth_to_color_enabled=1\n";
    if (!checked(rgb.start(), "start_color") || !checked(depth.start(), "start_depth")) {
        return false;
    }
    const auto start = std::chrono::steady_clock::now();
    VideoStream* streams[] = {&rgb, &depth};
    VideoFrameRef frames[2];
    unsigned counts[] = {0, 0};
    while (std::chrono::steady_clock::now() - start < std::chrono::seconds(9)) {
        int ready = -1;
        if (OpenNI::waitForAnyStream(streams, 2, &ready, 500) != STATUS_OK) continue;
        if (ready < 0 || ready > 1) return false;
        if (!checked(streams[ready]->readFrame(&frames[ready]), "read_frame")) return false;
        ++counts[ready];
        if (counts[0] < 20 || counts[1] < 20 ||
            !frames[0].isValid() || !frames[1].isValid()) continue;
        const auto a = frames[0].getTimestamp(), b = frames[1].getTimestamp();
        const auto gap = std::max(a, b) - std::min(a, b);
        if (!a || !b || gap > 20000) continue;
        std::cout << "color_frames=" << counts[0] << " depth_frames=" << counts[1]
                  << " timestamp_gap_us=" << gap << '\n';
        return save_color(frames[0], rgb_path) && save_depth(frames[1], depth_path);
    }
    std::cerr << "No timestamp pair within 20 ms. color_frames=" << counts[0]
              << " depth_frames=" << counts[1] << '\n';
    return false;
}

int main(int argc, char** argv) {
    if (argc != 3 || !checked(OpenNI::initialize(), "initialize")) return 1;
    const bool result = std::strcmp(argv[1], "--depth-only") == 0
        ? collect_depth(argv[2]) : collect(argv[1], argv[2]);
    OpenNI::shutdown();
    return result ? 0 : 1;
}
