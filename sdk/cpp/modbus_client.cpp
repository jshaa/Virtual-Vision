// Sample control program in C++ that talks to the virtual PLC over plain Modbus TCP, with no SDK and no third-party
// library. This is how an existing program built for a real PLC connects: only the IP address and port change.
//
// Start the simulation first:
//   vv serve samples/line-a/line-a.vvproj --scenario samples/line-a/external-program.scenario.json
// Build (Visual Studio developer prompt):
//   cl /EHsc /std:c++17 modbus_client.cpp ws2_32.lib
// Run:
//   modbus_client [host] [port] [cycles]
//
// Tag map of samples/line-a/line-a.vvproj: Part.Present = coil 0, Vision.Done = coil 2, Vision.Result = holding 0.
#include <winsock2.h>
#include <ws2tcpip.h>

#include <chrono>
#include <cstdint>
#include <iostream>
#include <stdexcept>
#include <string>
#include <thread>
#include <vector>

#pragma comment(lib, "ws2_32.lib")

namespace {

class ModbusClient {
public:
    ModbusClient(const std::string& host, const std::string& port) {
        addrinfo hints{};
        hints.ai_family = AF_INET;
        hints.ai_socktype = SOCK_STREAM;
        addrinfo* result = nullptr;
        if (getaddrinfo(host.c_str(), port.c_str(), &hints, &result) != 0) {
            throw std::runtime_error("Cannot resolve the PLC address.");
        }

        socket_ = socket(result->ai_family, result->ai_socktype, result->ai_protocol);
        const auto status = socket_ == INVALID_SOCKET ? SOCKET_ERROR : connect(socket_, result->ai_addr, static_cast<int>(result->ai_addrlen));
        freeaddrinfo(result);
        if (status == SOCKET_ERROR) {
            throw std::runtime_error("Cannot connect to the PLC.");
        }

        const BOOL noDelay = TRUE;
        setsockopt(socket_, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&noDelay), sizeof(noDelay));
    }

    ~ModbusClient() {
        if (socket_ != INVALID_SOCKET) {
            closesocket(socket_);
        }
    }

    ModbusClient(const ModbusClient&) = delete;
    ModbusClient& operator=(const ModbusClient&) = delete;

    bool ReadCoil(uint16_t address) {
        const auto response = Call({0x01, High(address), Low(address), 0x00, 0x01});
        return (response.at(2) & 0x01) != 0;
    }

    void WriteCoil(uint16_t address, bool value) {
        Call({0x05, High(address), Low(address), static_cast<uint8_t>(value ? 0xFF : 0x00), 0x00});
    }

    void WriteRegister(uint16_t address, uint16_t value) {
        Call({0x06, High(address), Low(address), High(value), Low(value)});
    }

private:
    static uint8_t High(uint16_t value) { return static_cast<uint8_t>(value >> 8); }
    static uint8_t Low(uint16_t value) { return static_cast<uint8_t>(value & 0xFF); }

    void ReadExactly(uint8_t* buffer, int length) {
        int done = 0;
        while (done < length) {
            const int read = recv(socket_, reinterpret_cast<char*>(buffer) + done, length - done, 0);
            if (read <= 0) {
                throw std::runtime_error("The PLC closed the connection.");
            }

            done += read;
        }
    }

    std::vector<uint8_t> Call(const std::vector<uint8_t>& pdu) {
        const auto id = ++transaction_;
        const auto length = static_cast<uint16_t>(pdu.size() + 1);
        std::vector<uint8_t> frame = {High(id), Low(id), 0, 0, High(length), Low(length), 1};
        frame.insert(frame.end(), pdu.begin(), pdu.end());
        if (send(socket_, reinterpret_cast<const char*>(frame.data()), static_cast<int>(frame.size()), 0) == SOCKET_ERROR) {
            throw std::runtime_error("Cannot send to the PLC.");
        }

        uint8_t header[7];
        ReadExactly(header, sizeof(header));
        const int responseLength = ((header[4] << 8) | header[5]) - 1;
        std::vector<uint8_t> response(responseLength);
        ReadExactly(response.data(), responseLength);
        if ((response.at(0) & 0x80) != 0) {
            throw std::runtime_error("The PLC returned Modbus exception " + std::to_string(response.at(1)));
        }

        return response;
    }

    SOCKET socket_ = INVALID_SOCKET;
    uint16_t transaction_ = 0;
};

void WaitForCoil(ModbusClient& plc, uint16_t address, bool expected) {
    while (plc.ReadCoil(address) != expected) {
        std::this_thread::sleep_for(std::chrono::milliseconds(2));
    }
}

}  // namespace

int main(int argc, char* argv[]) {
    const std::string host = argc > 1 ? argv[1] : "127.0.0.1";
    const std::string port = argc > 2 ? argv[2] : "1502";
    const int cycles = argc > 3 ? std::stoi(argv[3]) : 20;
    constexpr uint16_t PartPresent = 0;
    constexpr uint16_t VisionDone = 2;
    constexpr uint16_t VisionResult = 0;

    WSADATA wsa;
    if (WSAStartup(MAKEWORD(2, 2), &wsa) != 0) {
        std::cerr << "Cannot initialize sockets.\n";
        return 1;
    }

    int exitCode = 0;
    try {
        ModbusClient plc(host, port);
        for (int i = 1; i <= cycles; ++i) {
            const auto started = std::chrono::steady_clock::now();
            WaitForCoil(plc, PartPresent, true);

            // The real inspection work would run here.
            std::this_thread::sleep_for(std::chrono::milliseconds(30));

            plc.WriteRegister(VisionResult, 1);
            plc.WriteCoil(VisionDone, true);
            WaitForCoil(plc, PartPresent, false);
            plc.WriteCoil(VisionDone, false);

            const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(std::chrono::steady_clock::now() - started).count();
            std::cout << "cycle " << i << ": " << elapsed << " ms\n";
        }

        std::cout << "done: " << cycles << " cycles\n";
    } catch (const std::exception& ex) {
        std::cerr << "Error: " << ex.what() << "\n";
        exitCode = 1;
    }

    WSACleanup();
    return exitCode;
}
