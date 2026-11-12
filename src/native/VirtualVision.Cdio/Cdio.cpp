// VirtualVision's stand-in for CONTEC API-DIO cdio.dll.
//
// Placed next to a program that drives a CONTEC digital IO board, it is loaded instead of the driver's DLL. Each DioInit
// opens a TCP connection to the "cdio" face of a VirtualVision io.virtual device, and each call becomes one line of text
// and one reply (see plugins/VirtualVision.Drivers.Io.Virtual/CdioFace.cs). Function names, parameters and error codes
// follow the API so the program runs unchanged; the board itself is never touched.
//
// The face's address comes from the VV_CDIO_ENDPOINT environment variable, else from cdio.vv.ini next to this DLL
// (endpoint=host:port), else 127.0.0.1:50300.
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>

#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <map>
#include <memory>
#include <mutex>
#include <string>

namespace
{
    constexpr long Success = 0;
    constexpr long ErrDeviceName = 10000;
    constexpr long ErrInvalidId = 10001;
    constexpr long ErrCallDriver = 10002;
    constexpr long ErrBufferAddress = 10100;
    constexpr long ErrNotSupported = 20001;
    constexpr long ErrPortNumber = 20100;
    constexpr long ErrBitNumber = 20102;
    constexpr long ErrBitData = 20104;
    constexpr DWORD ReplyTimeoutMs = 5000;

    struct Session
    {
        SOCKET socket = INVALID_SOCKET;
        std::string pending;
        short inPorts = 0;
        short outPorts = 0;
        std::mutex lock;
    };

    std::mutex g_lock;
    std::map<short, std::shared_ptr<Session>> g_sessions;
    short g_nextId = 0;
    bool g_started = false;

    std::string ModuleFolder()
    {
        HMODULE module = nullptr;
        GetModuleHandleExA(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCSTR>(&ModuleFolder), &module);
        char path[MAX_PATH] = {};
        GetModuleFileNameA(module, path, MAX_PATH);
        std::string folder(path);
        const auto slash = folder.find_last_of("\\/");
        return slash == std::string::npos ? std::string() : folder.substr(0, slash + 1);
    }

    std::string Trim(const std::string& text)
    {
        const auto first = text.find_first_not_of(" \t\r\n");
        const auto last = text.find_last_not_of(" \t\r\n");
        return first == std::string::npos ? std::string() : text.substr(first, last - first + 1);
    }

    std::string Endpoint()
    {
        char value[256] = {};
        if (GetEnvironmentVariableA("VV_CDIO_ENDPOINT", value, sizeof(value)) > 0)
        {
            return Trim(value);
        }

        FILE* file = nullptr;
        if (fopen_s(&file, (ModuleFolder() + "cdio.vv.ini").c_str(), "r") == 0 && file != nullptr)
        {
            char line[256];
            std::string found;
            while (fgets(line, sizeof(line), file) != nullptr)
            {
                const std::string text = Trim(line);
                if (text.rfind("endpoint=", 0) == 0)
                {
                    found = Trim(text.substr(9));
                }
            }

            fclose(file);
            if (!found.empty())
            {
                return found;
            }
        }

        return "127.0.0.1:50300";
    }

    bool SendLine(Session& session, const std::string& line)
    {
        const std::string data = line + "\n";
        int sent = 0;
        while (sent < static_cast<int>(data.size()))
        {
            const int n = send(session.socket, data.c_str() + sent, static_cast<int>(data.size()) - sent, 0);
            if (n <= 0)
            {
                return false;
            }

            sent += n;
        }

        return true;
    }

    bool ReadLine(Session& session, std::string& line)
    {
        for (;;)
        {
            const auto end = session.pending.find('\n');
            if (end != std::string::npos)
            {
                line = Trim(session.pending.substr(0, end));
                session.pending.erase(0, end + 1);
                return true;
            }

            char buffer[256];
            const int n = recv(session.socket, buffer, sizeof(buffer), 0);
            if (n <= 0)
            {
                return false;
            }

            session.pending.append(buffer, n);
        }
    }

    // Sends one request and returns the API result; on success, value holds what followed "OK".
    long Exchange(Session& session, const std::string& request, std::string& value)
    {
        std::string reply;
        if (!SendLine(session, request) || !ReadLine(session, reply))
        {
            return ErrCallDriver;
        }

        if (reply.rfind("OK", 0) == 0)
        {
            value = Trim(reply.substr(2));
            return Success;
        }

        if (reply.rfind("NG", 0) == 0)
        {
            return std::strtol(reply.c_str() + 2, nullptr, 10);
        }

        return ErrCallDriver;
    }

    std::shared_ptr<Session> Find(short id)
    {
        std::lock_guard<std::mutex> guard(g_lock);
        const auto found = g_sessions.find(id);
        return found == g_sessions.end() ? nullptr : found->second;
    }

    long Request(short id, const std::string& request, std::string& value)
    {
        const auto session = Find(id);
        if (!session)
        {
            return ErrInvalidId;
        }

        std::lock_guard<std::mutex> guard(session->lock);
        return Exchange(*session, request, value);
    }

    long RequestNumber(short id, const std::string& request, unsigned char* data)
    {
        if (data == nullptr)
        {
            return ErrBufferAddress;
        }

        std::string value;
        const long result = Request(id, request, value);
        if (result == Success)
        {
            *data = static_cast<unsigned char>(std::strtol(value.c_str(), nullptr, 10));
        }

        return result;
    }

    long RequestOnly(short id, const std::string& request)
    {
        std::string value;
        return Request(id, request, value);
    }

    SOCKET Connect(const std::string& endpoint)
    {
        const auto colon = endpoint.find_last_of(':');
        if (colon == std::string::npos)
        {
            return INVALID_SOCKET;
        }

        const std::string host = endpoint.substr(0, colon);
        const std::string port = endpoint.substr(colon + 1);
        addrinfo hints = {};
        hints.ai_family = AF_INET;
        hints.ai_socktype = SOCK_STREAM;
        hints.ai_protocol = IPPROTO_TCP;
        addrinfo* found = nullptr;
        if (getaddrinfo(host.c_str(), port.c_str(), &hints, &found) != 0 || found == nullptr)
        {
            return INVALID_SOCKET;
        }

        SOCKET socket = ::socket(found->ai_family, found->ai_socktype, found->ai_protocol);
        if (socket != INVALID_SOCKET && connect(socket, found->ai_addr, static_cast<int>(found->ai_addrlen)) != 0)
        {
            closesocket(socket);
            socket = INVALID_SOCKET;
        }

        freeaddrinfo(found);
        if (socket != INVALID_SOCKET)
        {
            const DWORD timeout = ReplyTimeoutMs;
            setsockopt(socket, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&timeout), sizeof(timeout));
            BOOL noDelay = TRUE;
            setsockopt(socket, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&noDelay), sizeof(noDelay));
        }

        return socket;
    }
}

extern "C"
{
    long WINAPI DioInit(char* DeviceName, short* Id)
    {
        if (DeviceName == nullptr || Id == nullptr)
        {
            return ErrBufferAddress;
        }

        {
            std::lock_guard<std::mutex> guard(g_lock);
            if (!g_started)
            {
                WSADATA data;
                if (WSAStartup(MAKEWORD(2, 2), &data) != 0)
                {
                    return ErrCallDriver;
                }

                g_started = true;
            }
        }

        auto session = std::make_shared<Session>();
        session->socket = Connect(Endpoint());
        if (session->socket == INVALID_SOCKET)
        {
            return ErrCallDriver;
        }

        std::string value;
        const long result = Exchange(*session, std::string("HELLO ") + DeviceName, value);
        if (result != Success)
        {
            closesocket(session->socket);
            return result;
        }

        int inPorts = 0;
        int outPorts = 0;
        sscanf_s(value.c_str(), "%d %d", &inPorts, &outPorts);
        session->inPorts = static_cast<short>(inPorts);
        session->outPorts = static_cast<short>(outPorts);

        std::lock_guard<std::mutex> guard(g_lock);
        *Id = g_nextId++;
        g_sessions[*Id] = session;
        return Success;
    }

    long WINAPI DioExit(short Id)
    {
        std::shared_ptr<Session> session;
        {
            std::lock_guard<std::mutex> guard(g_lock);
            const auto found = g_sessions.find(Id);
            if (found == g_sessions.end())
            {
                return ErrInvalidId;
            }

            session = found->second;
            g_sessions.erase(found);
        }

        std::lock_guard<std::mutex> guard(session->lock);
        closesocket(session->socket);
        return Success;
    }

    long WINAPI DioResetDevice(short Id) { return RequestOnly(Id, "RESET"); }

    long WINAPI DioGetErrorString(long ErrorCode, char* ErrorString)
    {
        if (ErrorString == nullptr)
        {
            return ErrBufferAddress;
        }

        const char* text = "Unknown error (VirtualVision cdio).";
        switch (ErrorCode)
        {
        case Success: text = "Completed normally."; break;
        case ErrDeviceName: text = "The device name is not the one VirtualVision simulates."; break;
        case ErrInvalidId: text = "The ID is not one returned by DioInit."; break;
        case ErrCallDriver: text = "Cannot reach VirtualVision. Check that the project is running and the cdio face's address."; break;
        case ErrBufferAddress: text = "A buffer address is null."; break;
        case ErrNotSupported: text = "VirtualVision does not simulate this function."; break;
        case ErrPortNumber: text = "The port number is beyond the simulated board."; break;
        case ErrBitNumber: text = "The bit number is beyond the simulated board."; break;
        case ErrBitData: text = "Bit data must be 0 or 1."; break;
        default: break;
        }

        strcpy_s(ErrorString, 256, text);
        return Success;
    }

    long WINAPI DioInpBit(short Id, short BitNo, unsigned char* Data) { return RequestNumber(Id, "INB " + std::to_string(BitNo), Data); }
    long WINAPI DioInpByte(short Id, short PortNo, unsigned char* Data) { return RequestNumber(Id, "INP " + std::to_string(PortNo), Data); }
    long WINAPI DioEchoBackBit(short Id, short BitNo, unsigned char* Data) { return RequestNumber(Id, "ECHOB " + std::to_string(BitNo), Data); }
    long WINAPI DioEchoBackByte(short Id, short PortNo, unsigned char* Data) { return RequestNumber(Id, "ECHOP " + std::to_string(PortNo), Data); }

    long WINAPI DioOutBit(short Id, short BitNo, unsigned char Data)
    {
        return Data > 1 ? ErrBitData : RequestOnly(Id, "OUTB " + std::to_string(BitNo) + " " + std::to_string(Data));
    }

    long WINAPI DioOutByte(short Id, short PortNo, unsigned char Data)
    {
        return RequestOnly(Id, "OUTP " + std::to_string(PortNo) + " " + std::to_string(Data));
    }

    long WINAPI DioInpMultiBit(short Id, short* BitNo, short BitNum, unsigned char* Data)
    {
        if (BitNo == nullptr || Data == nullptr) return ErrBufferAddress;
        for (short i = 0; i < BitNum; i++)
        {
            const long result = DioInpBit(Id, BitNo[i], &Data[i]);
            if (result != Success) return result;
        }

        return Success;
    }

    long WINAPI DioOutMultiBit(short Id, short* BitNo, short BitNum, unsigned char* Data)
    {
        if (BitNo == nullptr || Data == nullptr) return ErrBufferAddress;
        for (short i = 0; i < BitNum; i++)
        {
            const long result = DioOutBit(Id, BitNo[i], Data[i]);
            if (result != Success) return result;
        }

        return Success;
    }

    long WINAPI DioInpMultiByte(short Id, short* PortNo, short PortNum, unsigned char* Data)
    {
        if (PortNo == nullptr || Data == nullptr) return ErrBufferAddress;
        for (short i = 0; i < PortNum; i++)
        {
            const long result = DioInpByte(Id, PortNo[i], &Data[i]);
            if (result != Success) return result;
        }

        return Success;
    }

    long WINAPI DioOutMultiByte(short Id, short* PortNo, short PortNum, unsigned char* Data)
    {
        if (PortNo == nullptr || Data == nullptr) return ErrBufferAddress;
        for (short i = 0; i < PortNum; i++)
        {
            const long result = DioOutByte(Id, PortNo[i], Data[i]);
            if (result != Success) return result;
        }

        return Success;
    }

    long WINAPI DioGetMaxPorts(short Id, short* InPortNum, short* OutPortNum)
    {
        if (InPortNum == nullptr || OutPortNum == nullptr) return ErrBufferAddress;
        const auto session = Find(Id);
        if (!session) return ErrInvalidId;
        *InPortNum = session->inPorts;
        *OutPortNum = session->outPorts;
        return Success;
    }

    // Settings a simulated board has no use for: accepted, so programs that set them at start-up keep going.
    long WINAPI DioSetDigitalFilter(short Id, short FilterValue) { (void)FilterValue; return Find(Id) ? Success : ErrInvalidId; }

    long WINAPI DioGetDigitalFilter(short Id, short* FilterValue)
    {
        if (FilterValue == nullptr) return ErrBufferAddress;
        *FilterValue = 0;
        return Find(Id) ? Success : ErrInvalidId;
    }

    long WINAPI DioSetIoDirection(short Id, unsigned long Direction) { (void)Direction; return Find(Id) ? Success : ErrInvalidId; }

    long WINAPI DioGetIoDirection(short Id, unsigned long* Direction)
    {
        if (Direction == nullptr) return ErrBufferAddress;
        *Direction = 0;
        return Find(Id) ? Success : ErrInvalidId;
    }

    long WINAPI DioQueryDeviceName(short Index, char* DeviceName, char* Device)
    {
        if (DeviceName == nullptr || Device == nullptr) return ErrBufferAddress;
        if (Index != 0) return ErrDeviceName;
        strcpy_s(DeviceName, 50, "DIO000");
        strcpy_s(Device, 50, "VirtualVision");
        return Success;
    }

    // Marks this DLL as VirtualVision's, so install and uninstall never mistake it for the vendor's.
    long WINAPI VvCdioVersion() { return 1; }
}

BOOL WINAPI DllMain(HINSTANCE, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_DETACH && g_started)
    {
        WSACleanup();
    }

    return TRUE;
}
