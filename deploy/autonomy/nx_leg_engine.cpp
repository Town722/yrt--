#include <NvInfer.h>
#include <cuda_runtime_api.h>

#include <fstream>
#include <iostream>
#include <iterator>
#include <stdexcept>
#include <vector>

class Logger : public nvinfer1::ILogger {
    void log(Severity severity, const char* message) noexcept override {
        if (severity <= Severity::kWARNING) std::cerr << message << '\n';
    }
};

void cuda_check(cudaError_t status) {
    if (status != cudaSuccess) throw std::runtime_error(cudaGetErrorString(status));
}

int main(int argc, char** argv) {
    try {
        if (argc != 2) throw std::runtime_error("Expected engine path");
        std::ifstream file(argv[1], std::ios::binary);
        if (!file) throw std::runtime_error("Cannot open engine");
        std::vector<char> bytes((std::istreambuf_iterator<char>(file)), {});
        Logger logger;
        auto* runtime = nvinfer1::createInferRuntime(logger);
        if (!runtime) throw std::runtime_error("Cannot create TensorRT runtime");
        auto* engine = runtime->deserializeCudaEngine(bytes.data(), bytes.size());
        if (!engine || engine->getNbBindings() != 3)
            throw std::runtime_error("Unexpected TensorRT bindings");
        const char* names[] = {"images", "output0", "output1"};
        const size_t sizes[] = {3 * 640 * 640, 1000 * 38, 32 * 160 * 160};
        int bindings[3];
        void* device[3] = {};
        std::vector<float> host[3];
        for (int i = 0; i < 3; ++i) {
            const int id = engine->getBindingIndex(names[i]);
            if (id < 0 || engine->getBindingDataType(id) != nvinfer1::DataType::kFLOAT
                    || engine->bindingIsInput(id) != (i == 0))
                throw std::runtime_error("Unexpected TensorRT binding type");
            const auto dimensions = engine->getBindingDimensions(id);
            size_t count = 1;
            for (int axis = 0; axis < dimensions.nbDims; ++axis) {
                if (dimensions.d[axis] <= 0) throw std::runtime_error("Expected static shape");
                count *= dimensions.d[axis];
            }
            if (count != sizes[i]) throw std::runtime_error("Unexpected TensorRT binding size");
            bindings[i] = id;
            host[i].resize(count);
            cuda_check(cudaMalloc(&device[id], count * sizeof(float)));
        }
        auto* context = engine->createExecutionContext();
        if (!context) throw std::runtime_error("Cannot create TensorRT execution context");
        std::cout.put('R').flush();
        while (std::cin.read(reinterpret_cast<char*>(host[0].data()), sizes[0] * sizeof(float))) {
            cuda_check(cudaMemcpy(device[bindings[0]], host[0].data(), sizes[0] * sizeof(float),
                                  cudaMemcpyHostToDevice));
            if (!context->executeV2(device)) throw std::runtime_error("TensorRT inference failed");
            for (int i = 1; i <= 2; ++i) {
                cuda_check(cudaMemcpy(host[i].data(), device[bindings[i]], sizes[i] * sizeof(float),
                                      cudaMemcpyDeviceToHost));
                std::cout.write(reinterpret_cast<char*>(host[i].data()), sizes[i] * sizeof(float));
            }
            std::cout.flush();
            if (!std::cout) break;
        }
        context->destroy();
        for (auto ptr : device) cudaFree(ptr);
        engine->destroy();
        runtime->destroy();
    } catch (const std::exception& error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
    return 0;
}
