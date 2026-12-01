#include "MxCore.h"

#include <ws2tcpip.h>

#include <algorithm>
#include <cwctype>
#include <cstdio>

#include "MxForwarders.inc"

namespace mx
{
    namespace
    {
        // Real modules accept at most 960 words per request. Staying below keeps behavior the same if a request ever
        // reaches other MC servers.
        constexpr LONG MaxWordsPerRequest = 900;
        constexpr size_t MaxRandomPerRequest = 150;

        constexpr WORD BatchRead = 0x0401;
        constexpr WORD BatchWrite = 0x1401;
        constexpr WORD RandomRead = 0x0403;
        constexpr WORD RandomWrite = 0x1402;
        constexpr WORD ReadModel = 0x0101;
        constexpr WORD RemoteRun = 0x1001;
        constexpr WORD RemoteStop = 0x1002;
        constexpr WORD RemotePause = 0x1003;
        constexpr WORD WordUnits = 0x0000;
        constexpr WORD BitUnits = 0x0001;

        struct DeviceSpec
        {
            const wchar_t* name;
            BYTE code;
            bool isBit;
            bool isHex;
        };

        // MC protocol device codes. Names follow "8.2 Device Types" of the MX Component manual.
        const DeviceSpec Devices[] =
        {
            { L"SM", 0x91, true, false }, { L"SD", 0xA9, false, false }, { L"X", 0x9C, true, true }, { L"Y", 0x9D, true, true },
            { L"M", 0x90, true, false }, { L"L", 0x92, true, false }, { L"F", 0x93, true, false }, { L"V", 0x94, true, false },
            { L"B", 0xA0, true, true }, { L"D", 0xA8, false, false }, { L"W", 0xB4, false, true },
            { L"TS", 0xC1, true, false }, { L"TC", 0xC0, true, false }, { L"TN", 0xC2, false, false },
            { L"CS", 0xC4, true, false }, { L"CC", 0xC3, true, false }, { L"CN", 0xC5, false, false },
            { L"STS", 0xC7, true, false }, { L"SS", 0xC7, true, false }, { L"STC", 0xC6, true, false }, { L"SC", 0xC6, true, false },
            { L"STN", 0xC8, false, false }, { L"SN", 0xC8, false, false },
            { L"SB", 0xA1, true, true }, { L"SW", 0xB5, false, true }, { L"DX", 0xA2, true, true }, { L"DY", 0xA3, true, true },
            { L"Z", 0xCC, false, false }, { L"R", 0xAF, false, false }, { L"ZR", 0xB0, false, false },
        };

        // Devices the manual lists that have no virtual PLC counterpart yet. They answer "not supported" with a log line,
        // which is easier to diagnose than the "unknown device" a typo gets.
        const wchar_t* const KnownUnsupported[] =
        {
            L"FX", L"FY", L"FD", L"A", L"LTS", L"LTC", L"LTN", L"LCS", L"LCC", L"LCN", L"LSTS", L"LSS", L"LSTC", L"LSC", L"LSTN", L"LSN", L"LZ", L"RD",
        };

        struct DefaultProperty
        {
            const wchar_t* name;
            LONG number;
            const wchar_t* text;
        };

        const DefaultProperty PropertyDefaults[] = { MX_PROPERTY_DEFAULTS };

        struct CpuCode
        {
            const wchar_t* model;
            LONG code;
        };

        // GetCpuType reports MX Component's own CPU codes (ActDefine.h), not the model code the MC protocol carries.
        const CpuCode CpuCodes[] =
        {
            { L"R00CPU", 0x1201 }, { L"R01CPU", 0x1202 }, { L"R02CPU", 0x1203 }, { L"R04CPU", 0x1001 }, { L"R08CPU", 0x1002 },
            { L"R16CPU", 0x1003 }, { L"R32CPU", 0x1004 }, { L"R120CPU", 0x1005 }, { L"R04ENCPU", 0x1008 }, { L"R08ENCPU", 0x1009 },
            { L"R16ENCPU", 0x100A }, { L"R32ENCPU", 0x100B }, { L"R120ENCPU", 0x100C }, { L"R08PCPU", 0x1102 }, { L"R16PCPU", 0x1103 },
            { L"R32PCPU", 0x1104 }, { L"R120PCPU", 0x1105 }, { L"Q03UDCPU", 0x70 }, { L"Q04UDHCPU", 0x71 }, { L"Q06UDHCPU", 0x72 },
            { L"Q13UDHCPU", 0x73 }, { L"Q26UDHCPU", 0x74 }, { L"Q10UDHCPU", 0x75 }, { L"Q20UDHCPU", 0x76 }, { L"Q03UDECPU", 0x90 },
            { L"Q04UDEHCPU", 0x91 }, { L"Q06UDEHCPU", 0x92 }, { L"Q13UDEHCPU", 0x93 }, { L"Q26UDEHCPU", 0x94 }, { L"Q10UDEHCPU", 0x95 },
            { L"Q20UDEHCPU", 0x96 }, { L"Q50UDEHCPU", 0x98 }, { L"Q100UDEHCPU", 0x9A }, { L"Q03UDVCPU", 0xD1 }, { L"Q04UDVCPU", 0xD2 },
            { L"Q06UDVCPU", 0xD3 }, { L"Q13UDVCPU", 0xD4 }, { L"Q26UDVCPU", 0xD5 }, { L"L02CPU", 0xA1 }, { L"L26CPU-BT", 0xA2 },
            { L"L26CPU", 0xA4 }, { L"L06CPU", 0xA5 }, { L"FX5U", 0x210 }, { L"FX5UJ", 0x211 }, { L"FX3U", 0x208 }, { L"FX3G", 0x209 },
        };

        std::wstring Upper(std::wstring text)
        {
            std::transform(text.begin(), text.end(), text.begin(), [](wchar_t c) { return static_cast<wchar_t>(std::towupper(c)); });
            return text;
        }

        std::wstring Trim(const std::wstring& text)
        {
            const auto first = text.find_first_not_of(L" \t\r\n");
            if (first == std::wstring::npos)
            {
                return std::wstring();
            }

            return text.substr(first, text.find_last_not_of(L" \t\r\n") - first + 1);
        }

        std::wstring ModuleDirectory()
        {
            HMODULE module = nullptr;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT, reinterpret_cast<LPCWSTR>(&ModuleDirectory), &module);
            wchar_t path[MAX_PATH] = {};
            GetModuleFileNameW(module, path, MAX_PATH);
            std::wstring text(path);
            const auto slash = text.find_last_of(L"\\/");
            return slash == std::wstring::npos ? std::wstring() : text.substr(0, slash);
        }

        bool FileExists(const std::wstring& path)
        {
            const DWORD attributes = GetFileAttributesW(path.c_str());
            return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY) == 0;
        }

        // The environment variable exists for tests. An install keeps the file next to the x86 and x64 folders.
        std::wstring ConfigPath()
        {
            wchar_t fromEnvironment[MAX_PATH] = {};
            if (GetEnvironmentVariableW(L"VIRTUALVISION_MXSHIM_CONFIG", fromEnvironment, MAX_PATH) > 0)
            {
                return fromEnvironment;
            }

            const std::wstring here = ModuleDirectory();
            const std::wstring beside = here + L"\\mxshim.ini";
            return FileExists(beside) ? beside : here + L"\\..\\mxshim.ini";
        }

        std::wstring ReadIni(const std::wstring& path, const wchar_t* section, const std::wstring& key)
        {
            wchar_t buffer[256] = {};
            GetPrivateProfileStringW(section, key.c_str(), L"", buffer, 256, path.c_str());
            return Trim(buffer);
        }

        bool SectionHasEntries(const std::wstring& path, const wchar_t* section)
        {
            wchar_t buffer[64] = {};
            return GetPrivateProfileSectionW(section, buffer, 64, path.c_str()) > 0;
        }

        bool ParseEndpoint(const std::wstring& text, Settings& settings)
        {
            const auto colon = text.find_last_of(L':');
            if (colon == std::wstring::npos || colon == 0)
            {
                return false;
            }

            const int port = _wtoi(text.c_str() + colon + 1);
            if (port <= 0 || port > 65535)
            {
                return false;
            }

            settings.host = text.substr(0, colon);
            settings.port = port;
            return true;
        }

        void AppendAddress(std::vector<BYTE>& body, const Device& device, DWORD address)
        {
            body.push_back(static_cast<BYTE>(address & 0xFF));
            body.push_back(static_cast<BYTE>((address >> 8) & 0xFF));
            body.push_back(static_cast<BYTE>((address >> 16) & 0xFF));
            body.push_back(device.code);
        }

        void AppendWord(std::vector<BYTE>& body, DWORD value)
        {
            body.push_back(static_cast<BYTE>(value & 0xFF));
            body.push_back(static_cast<BYTE>((value >> 8) & 0xFF));
        }

        DWORD DigitMask(int digits)
        {
            return digits >= 8 ? 0xFFFFFFFFu : (1u << (digits * 4)) - 1u;
        }

        bool SendAll(SOCKET socket, const BYTE* data, int length)
        {
            while (length > 0)
            {
                const int sent = send(socket, reinterpret_cast<const char*>(data), length, 0);
                if (sent <= 0)
                {
                    return false;
                }

                data += sent;
                length -= sent;
            }

            return true;
        }

        // Returns 0 on success, otherwise the MX code for what went wrong.
        LONG ReceiveAll(SOCKET socket, BYTE* data, int length)
        {
            while (length > 0)
            {
                const int received = recv(socket, reinterpret_cast<char*>(data), length, 0);
                if (received == 0)
                {
                    return code::Receive;
                }

                if (received < 0)
                {
                    return WSAGetLastError() == WSAETIMEDOUT ? code::Timeout : code::Receive;
                }

                data += received;
                length -= received;
            }

            return code::Ok;
        }

        void EnsureWinsock()
        {
            static const int started = []
            {
                WSADATA data;
                return WSAStartup(MAKEWORD(2, 2), &data);
            }();
            (void)started;
        }
    }

    LONG ParseDevice(const std::wstring& raw, Device& device)
    {
        const std::wstring text = Upper(Trim(raw));
        device = Device();
        device.text = text;
        if (text.empty())
        {
            return code::DeviceName;
        }

        // Direct access (J1\W0, U20\G100) reaches modules the virtual PLC does not have.
        if (text.find(L'\\') != std::wstring::npos)
        {
            return code::NotSupported;
        }

        size_t index = 0;
        if (text[0] == L'K' && text.size() > 1 && std::iswdigit(text[1]))
        {
            device.digits = text[1] - L'0';
            index = 2;
            if (device.digits < 1 || device.digits > 8)
            {
                return code::DeviceName;
            }
        }

        // Hexadecimal device numbers can start with letters, so the longest known name wins: "B1F" is B + 1F, "SB1" is SB + 1.
        const DeviceSpec* match = nullptr;
        size_t matchLength = 0;
        for (const auto& spec : Devices)
        {
            const size_t length = wcslen(spec.name);
            if (length > matchLength && text.compare(index, length, spec.name) == 0 && text.size() > index + length)
            {
                match = &spec;
                matchLength = length;
            }
        }

        size_t unsupportedLength = 0;
        for (const auto* name : KnownUnsupported)
        {
            const size_t length = wcslen(name);
            if (text.compare(index, length, name) == 0 && text.size() > index + length && std::iswdigit(text[index + length]))
            {
                unsupportedLength = (std::max)(unsupportedLength, length);
            }
        }

        if (unsupportedLength > matchLength)
        {
            return code::NotSupported;
        }

        if (match == nullptr)
        {
            return code::DeviceName;
        }

        std::wstring number = text.substr(index + matchLength);

        // A bit of a word device, as in "D100.F": the word's number, a dot and one hexadecimal bit number.
        const size_t dot = number.find(L'.');
        if (dot != std::wstring::npos)
        {
            const std::wstring bitText = number.substr(dot + 1);
            number = number.substr(0, dot);
            if (match->isBit || device.digits > 0 || number.empty() || bitText.size() != 1 || !std::iswxdigit(bitText[0]))
            {
                return code::DeviceName;
            }

            device.bit = std::iswdigit(bitText[0]) ? bitText[0] - L'0' : bitText[0] - L'A' + 10;
        }

        const int radix = match->isHex ? 16 : 10;
        DWORD value = 0;
        for (const wchar_t c : number)
        {
            int digit;
            if (c >= L'0' && c <= L'9')
            {
                digit = c - L'0';
            }
            else if (c >= L'A' && c <= L'F')
            {
                digit = c - L'A' + 10;
            }
            else
            {
                return code::DeviceName;
            }

            if (digit >= radix)
            {
                return code::DeviceNumber;
            }

            if (value > 0x00FFFFFFu)
            {
                return code::DeviceNumber;
            }

            value = (value * radix) + digit;
        }

        if (value > 0x00FFFFFFu)
        {
            return code::DeviceNumber;
        }

        if (device.digits > 0 && !match->isBit)
        {
            return code::DeviceName;
        }

        device.code = match->code;
        device.isBit = match->isBit;
        device.address = value;
        return code::Ok;
    }

    std::vector<std::wstring> SplitDeviceList(const std::wstring& list)
    {
        std::vector<std::wstring> entries;
        size_t start = 0;
        while (start <= list.size())
        {
            auto end = list.find(L'\n', start);
            if (end == std::wstring::npos)
            {
                end = list.size();
            }

            const std::wstring entry = Trim(list.substr(start, end - start));
            if (!entry.empty())
            {
                entries.push_back(entry);
            }

            start = end + 1;
        }

        return entries;
    }

    void Log(const std::wstring& message)
    {
        wchar_t base[MAX_PATH] = {};
        if (GetEnvironmentVariableW(L"LOCALAPPDATA", base, MAX_PATH) == 0)
        {
            return;
        }

        std::wstring path(base);
        path += L"\\VirtualVision";
        CreateDirectoryW(path.c_str(), nullptr);
        path += L"\\logs";
        CreateDirectoryW(path.c_str(), nullptr);

        SYSTEMTIME now;
        GetLocalTime(&now);
        wchar_t name[64];
        swprintf_s(name, L"\\mxshim-%04d%02d%02d.log", now.wYear, now.wMonth, now.wDay);
        path += name;

        wchar_t stamp[64];
        swprintf_s(stamp, L"%02d:%02d:%02d.%03d [%lu] ", now.wHour, now.wMinute, now.wSecond, now.wMilliseconds, GetCurrentProcessId());
        const std::wstring line = stamp + message + L"\r\n";
        const int length = WideCharToMultiByte(CP_UTF8, 0, line.c_str(), -1, nullptr, 0, nullptr, nullptr);
        if (length <= 1)
        {
            return;
        }

        std::string utf8(static_cast<size_t>(length) - 1, '\0');
        WideCharToMultiByte(CP_UTF8, 0, line.c_str(), -1, &utf8[0], length, nullptr, nullptr);

        const HANDLE file = CreateFileW(path.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file != INVALID_HANDLE_VALUE)
        {
            DWORD written = 0;
            WriteFile(file, utf8.data(), static_cast<DWORD>(utf8.size()), &written, nullptr);
            CloseHandle(file);
        }
    }

    class Core::Lock
    {
    public:
        explicit Lock(CRITICAL_SECTION& section)
            : _section(section)
        {
            EnterCriticalSection(&_section);
        }

        ~Lock()
        {
            LeaveCriticalSection(&_section);
        }

        Lock(const Lock&) = delete;
        Lock& operator=(const Lock&) = delete;

    private:
        CRITICAL_SECTION& _section;
    };

    Core::Core(bool programType)
        : _programType(programType)
    {
        InitializeCriticalSection(&_lock);
        for (const auto& property : PropertyDefaults)
        {
            if (property.text != nullptr)
            {
                _strings[property.name] = property.text;
            }
            else
            {
                _longs[property.name] = property.number;
            }
        }

        _longs[L"ActLogicalStationNumber"] = 0;
        _strings[L"ActPassword"] = L"";
    }

    Core::~Core()
    {
        StopMonitor();
        CloseSocketLocked();
        DeleteCriticalSection(&_lock);
    }

    void Core::SetStatusCallback(StatusCallback callback)
    {
        Lock lock(_lock);
        _statusCallback = std::move(callback);
    }

    HRESULT Core::GetProperty(const wchar_t* name, LONG* value)
    {
        if (value == nullptr)
        {
            return E_POINTER;
        }

        Lock lock(_lock);
        *value = _longs[name];
        return S_OK;
    }

    HRESULT Core::SetProperty(const wchar_t* name, LONG value)
    {
        Lock lock(_lock);
        _longs[name] = value;
        return S_OK;
    }

    HRESULT Core::GetProperty(const wchar_t* name, BSTR* value)
    {
        if (value == nullptr)
        {
            return E_POINTER;
        }

        Lock lock(_lock);
        *value = SysAllocString(_strings[name].c_str());
        return *value == nullptr ? E_OUTOFMEMORY : S_OK;
    }

    HRESULT Core::SetProperty(const wchar_t* name, BSTR value)
    {
        Lock lock(_lock);
        _strings[name] = value == nullptr ? L"" : value;
        return S_OK;
    }

    LONG Core::Unsupported(const wchar_t* function)
    {
        Log(std::wstring(L"미지원 함수 호출: ") + function);
        return code::NotSupported;
    }

    LONG Core::Open()
    {
        Lock lock(_lock);
        return OpenLocked();
    }

    LONG Core::OpenLocked()
    {
        if (_open)
        {
            return code::AlreadyOpen;
        }

        const std::wstring config = ConfigPath();
        Settings settings;
        const std::wstring fallback = ReadIni(config, L"default", L"endpoint");
        if (!fallback.empty() && !ParseEndpoint(fallback, settings))
        {
            Log(L"mxshim.ini의 endpoint가 잘못되었습니다: " + fallback);
        }

        // The virtual PLC does not depend on what the real network looked like, so each route is mapped in the ini file.
        std::wstring route;
        if (_programType)
        {
            route = ReadIni(config, L"host", _strings[L"ActHostAddress"]);
        }
        else
        {
            const std::wstring station = std::to_wstring(_longs[L"ActLogicalStationNumber"]);
            route = ReadIni(config, L"station", station);

            // A station that does not exist fails on a real PC too. It must fail here, or a program with the wrong station
            // number would pass a test it fails on site.
            if (route.empty() && SectionHasEntries(config, L"station"))
            {
                Log(L"mxshim.ini [station]에 없는 논리 국번입니다: " + station);
                return code::StationNotConfigured;
            }
        }

        if (!route.empty() && !ParseEndpoint(route, settings))
        {
            Log(L"mxshim.ini의 연결 대상이 잘못되었습니다: " + route);
            return code::StationNotConfigured;
        }

        const std::wstring timeoutText = ReadIni(config, L"default", L"timeout_ms");
        const LONG propertyTimeout = _longs[L"ActTimeOut"];
        _timeoutMs = !timeoutText.empty() ? static_cast<DWORD>(_wtoi(timeoutText.c_str())) : (_programType && propertyTimeout > 0 ? static_cast<DWORD>(propertyTimeout) : 10000u);

        EnsureWinsock();
        ADDRINFOW hints = {};
        hints.ai_family = AF_UNSPEC;
        hints.ai_socktype = SOCK_STREAM;
        hints.ai_protocol = IPPROTO_TCP;
        ADDRINFOW* addresses = nullptr;
        if (GetAddrInfoW(settings.host.c_str(), std::to_wstring(settings.port).c_str(), &hints, &addresses) != 0)
        {
            Log(L"연결 대상을 찾을 수 없습니다: " + settings.host);
            return code::Connection;
        }

        SOCKET connected = INVALID_SOCKET;
        for (auto* address = addresses; address != nullptr && connected == INVALID_SOCKET; address = address->ai_next)
        {
            SOCKET candidate = socket(address->ai_family, address->ai_socktype, address->ai_protocol);
            if (candidate == INVALID_SOCKET)
            {
                continue;
            }

            if (connect(candidate, address->ai_addr, static_cast<int>(address->ai_addrlen)) == 0)
            {
                connected = candidate;
            }
            else
            {
                closesocket(candidate);
            }
        }

        FreeAddrInfoW(addresses);
        if (connected == INVALID_SOCKET)
        {
            Log(L"가상 PLC에 연결하지 못했습니다: " + settings.host + L":" + std::to_wstring(settings.port) + L". VirtualVision에서 프로젝트를 실행 중인지 확인하세요.");
            return code::Connection;
        }

        const BOOL noDelay = TRUE;
        setsockopt(connected, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&noDelay), sizeof(noDelay));
        const DWORD timeout = _timeoutMs;
        setsockopt(connected, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&timeout), sizeof(timeout));
        setsockopt(connected, SOL_SOCKET, SO_SNDTIMEO, reinterpret_cast<const char*>(&timeout), sizeof(timeout));

        _socket = connected;
        _open = true;
        Log(L"Open: " + settings.host + L":" + std::to_wstring(settings.port));
        return code::Ok;
    }

    void Core::CloseSocketLocked()
    {
        if (_socket != INVALID_SOCKET)
        {
            closesocket(_socket);
            _socket = INVALID_SOCKET;
        }
    }

    LONG Core::Close()
    {
        StopMonitor();
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        CloseSocketLocked();
        _open = false;
        return code::Ok;
    }

    LONG Core::Connect()
    {
        return Unsupported(L"Connect");
    }

    LONG Core::Disconnect()
    {
        return Unsupported(L"Disconnect");
    }

    LONG Core::CheckControl()
    {
        Lock lock(_lock);
        return _open ? code::Ok : code::NotOpen;
    }

    LONG Core::Request(WORD command, WORD subcommand, const std::vector<BYTE>& body, std::vector<BYTE>& reply)
    {
        if (_socket == INVALID_SOCKET)
        {
            return code::Receive;
        }

        const size_t dataLength = 6 + body.size();
        std::vector<BYTE> frame;
        frame.reserve(9 + dataLength + 2);
        const BYTE header[] = { 0x50, 0x00, 0x00, 0xFF, 0xFF, 0x03, 0x00 };
        frame.insert(frame.end(), header, header + sizeof(header));
        AppendWord(frame, static_cast<DWORD>(dataLength));
        AppendWord(frame, 0x0010);
        AppendWord(frame, command);
        AppendWord(frame, subcommand);
        frame.insert(frame.end(), body.begin(), body.end());

        if (!SendAll(_socket, frame.data(), static_cast<int>(frame.size())))
        {
            CloseSocketLocked();
            return code::Receive;
        }

        BYTE head[9];
        LONG result = ReceiveAll(_socket, head, sizeof(head));
        if (result != code::Ok)
        {
            CloseSocketLocked();
            return result;
        }

        if (head[0] != 0xD0 || head[1] != 0x00)
        {
            Log(L"MC 응답 형식이 잘못되었습니다.");
            CloseSocketLocked();
            return code::Receive;
        }

        const int length = head[7] | (head[8] << 8);
        if (length < 2)
        {
            CloseSocketLocked();
            return code::Receive;
        }

        std::vector<BYTE> payload(static_cast<size_t>(length));
        result = ReceiveAll(_socket, payload.data(), length);
        if (result != code::Ok)
        {
            CloseSocketLocked();
            return result;
        }

        const WORD endCode = static_cast<WORD>(payload[0] | (payload[1] << 8));
        if (endCode != 0)
        {
            return code::CpuEndCodeBase | endCode;
        }

        reply.assign(payload.begin() + 2, payload.end());
        return code::Ok;
    }

    LONG Core::ReadWords(const Device& device, DWORD address, LONG points, std::vector<WORD>& words)
    {
        words.clear();
        words.reserve(static_cast<size_t>(points));
        const DWORD step = device.isBit ? 16u : 1u;
        LONG done = 0;
        while (done < points)
        {
            const LONG count = (std::min)(points - done, MaxWordsPerRequest);
            std::vector<BYTE> body;
            AppendAddress(body, device, address + (static_cast<DWORD>(done) * step));
            AppendWord(body, static_cast<DWORD>(count));
            std::vector<BYTE> reply;
            const LONG result = Request(BatchRead, WordUnits, body, reply);
            if (result != code::Ok)
            {
                return result;
            }

            if (reply.size() != static_cast<size_t>(count) * 2)
            {
                return code::Receive;
            }

            for (LONG i = 0; i < count; ++i)
            {
                words.push_back(static_cast<WORD>(reply[static_cast<size_t>(i) * 2] | (reply[(static_cast<size_t>(i) * 2) + 1] << 8)));
            }

            done += count;
        }

        return code::Ok;
    }

    LONG Core::WriteWords(const Device& device, DWORD address, const std::vector<WORD>& words)
    {
        const DWORD step = device.isBit ? 16u : 1u;
        size_t done = 0;
        while (done < words.size())
        {
            const size_t count = (std::min)(words.size() - done, static_cast<size_t>(MaxWordsPerRequest));
            std::vector<BYTE> body;
            AppendAddress(body, device, address + (static_cast<DWORD>(done) * step));
            AppendWord(body, static_cast<DWORD>(count));
            for (size_t i = 0; i < count; ++i)
            {
                AppendWord(body, words[done + i]);
            }

            std::vector<BYTE> reply;
            const LONG result = Request(BatchWrite, WordUnits, body, reply);
            if (result != code::Ok)
            {
                return result;
            }

            done += count;
        }

        return code::Ok;
    }

    LONG Core::ReadBlock(BSTR text, LONG size, std::vector<WORD>& words)
    {
        if (!_open)
        {
            return code::NotOpen;
        }

        Device device;
        LONG result = ParseDevice(text == nullptr ? L"" : text, device);
        if (result != code::Ok)
        {
            if (result == code::NotSupported)
            {
                Log(L"미지원 디바이스: " + device.text);
            }

            return result;
        }

        if (device.digits != 0 && device.digits != 4)
        {
            return code::DeviceName;
        }

        if (size <= 0)
        {
            return code::Size;
        }

        return ReadWords(device, device.address, size, words);
    }

    LONG Core::WriteBlock(BSTR text, const std::vector<WORD>& words)
    {
        if (!_open)
        {
            return code::NotOpen;
        }

        Device device;
        const LONG result = ParseDevice(text == nullptr ? L"" : text, device);
        if (result != code::Ok)
        {
            if (result == code::NotSupported)
            {
                Log(L"미지원 디바이스: " + device.text);
            }

            return result;
        }

        if (device.digits != 0 && device.digits != 4)
        {
            return code::DeviceName;
        }

        if (words.empty())
        {
            return code::Size;
        }

        return WriteWords(device, device.address, words);
    }

    LONG Core::ReadDeviceBlock(BSTR device, LONG size, LONG* data)
    {
        if (data == nullptr)
        {
            return code::Size;
        }

        Lock lock(_lock);
        std::vector<WORD> words;
        const LONG result = ReadBlock(device, size, words);
        if (result == code::Ok)
        {
            // The LONG functions leave the upper two bytes zero, so a negative word reads as 65526, not -10 (manual 11.1).
            std::transform(words.begin(), words.end(), data, [](WORD value) { return static_cast<LONG>(value); });
        }

        return result;
    }

    LONG Core::ReadDeviceBlock2(BSTR device, LONG size, SHORT* data)
    {
        if (data == nullptr)
        {
            return code::Size;
        }

        Lock lock(_lock);
        std::vector<WORD> words;
        const LONG result = ReadBlock(device, size, words);
        if (result == code::Ok)
        {
            std::transform(words.begin(), words.end(), data, [](WORD value) { return static_cast<SHORT>(value); });
        }

        return result;
    }

    LONG Core::WriteDeviceBlock(BSTR device, LONG size, LONG* data)
    {
        if (data == nullptr || size <= 0)
        {
            Lock lock(_lock);
            return _open ? code::Size : code::NotOpen;
        }

        std::vector<WORD> words(static_cast<size_t>(size));
        std::transform(data, data + size, words.begin(), [](LONG value) { return static_cast<WORD>(value & 0xFFFF); });
        Lock lock(_lock);
        return WriteBlock(device, words);
    }

    LONG Core::WriteDeviceBlock2(BSTR device, LONG size, SHORT* data)
    {
        if (data == nullptr || size <= 0)
        {
            Lock lock(_lock);
            return _open ? code::Size : code::NotOpen;
        }

        std::vector<WORD> words(static_cast<size_t>(size));
        std::transform(data, data + size, words.begin(), [](SHORT value) { return static_cast<WORD>(value); });
        Lock lock(_lock);
        return WriteBlock(device, words);
    }

    LONG Core::ParseList(BSTR list, LONG size, std::vector<Device>& devices)
    {
        const auto entries = SplitDeviceList(list == nullptr ? L"" : list);
        if (size <= 0 || static_cast<size_t>(size) > entries.size())
        {
            return code::Size;
        }

        devices.resize(static_cast<size_t>(size));
        for (size_t i = 0; i < devices.size(); ++i)
        {
            LONG result = ParseDevice(entries[i], devices[i]);
            if (result == code::Ok && devices[i].bit >= 0)
            {
                // Bits of word devices are read and written one at a time (GetDevice, SetDevice), not in lists.
                result = code::NotSupported;
            }

            if (result != code::Ok)
            {
                if (result == code::NotSupported)
                {
                    Log(L"미지원 디바이스: " + devices[i].text);
                }

                return result;
            }
        }

        return code::Ok;
    }

    LONG Core::ReadRandom(const std::vector<Device>& devices, std::vector<DWORD>& values)
    {
        values.assign(devices.size(), 0);
        size_t start = 0;
        while (start < devices.size())
        {
            const size_t count = (std::min)(devices.size() - start, MaxRandomPerRequest);
            std::vector<size_t> words;
            std::vector<size_t> dwords;
            for (size_t i = start; i < start + count; ++i)
            {
                (devices[i].digits > 4 ? dwords : words).push_back(i);
            }

            std::vector<BYTE> body;
            body.push_back(static_cast<BYTE>(words.size()));
            body.push_back(static_cast<BYTE>(dwords.size()));
            for (const size_t i : words)
            {
                AppendAddress(body, devices[i], devices[i].address);
            }

            for (const size_t i : dwords)
            {
                AppendAddress(body, devices[i], devices[i].address);
            }

            std::vector<BYTE> reply;
            const LONG result = Request(RandomRead, WordUnits, body, reply);
            if (result != code::Ok)
            {
                return result;
            }

            if (reply.size() != (words.size() * 2) + (dwords.size() * 4))
            {
                return code::Receive;
            }

            size_t offset = 0;
            for (const size_t i : words)
            {
                DWORD value = reply[offset] | (reply[offset + 1] << 8);
                offset += 2;
                if (devices[i].digits > 0)
                {
                    value &= DigitMask(devices[i].digits);
                }
                else if (devices[i].isBit)
                {
                    value &= 1u;
                }

                values[i] = value;
            }

            for (const size_t i : dwords)
            {
                DWORD value = static_cast<DWORD>(reply[offset]) | (static_cast<DWORD>(reply[offset + 1]) << 8) | (static_cast<DWORD>(reply[offset + 2]) << 16) | (static_cast<DWORD>(reply[offset + 3]) << 24);
                offset += 4;
                values[i] = value & DigitMask(devices[i].digits);
            }

            start += count;
        }

        return code::Ok;
    }

    LONG Core::WriteRandom(const std::vector<Device>& devices, const std::vector<DWORD>& values)
    {
        // Bits and words travel in different subcommands. K-digit values go bit by bit, so K2M0 cannot disturb M8 and up.
        std::vector<std::pair<Device, BYTE>> bits;
        std::vector<std::pair<Device, WORD>> words;
        for (size_t i = 0; i < devices.size(); ++i)
        {
            const Device& device = devices[i];
            if (device.digits > 0)
            {
                for (int bit = 0; bit < device.digits * 4; ++bit)
                {
                    Device one = device;
                    one.address = device.address + static_cast<DWORD>(bit);
                    bits.emplace_back(one, static_cast<BYTE>((values[i] >> bit) & 1u));
                }
            }
            else if (device.isBit)
            {
                bits.emplace_back(device, static_cast<BYTE>(values[i] & 1u));
            }
            else
            {
                words.emplace_back(device, static_cast<WORD>(values[i] & 0xFFFFu));
            }
        }

        for (size_t start = 0; start < bits.size(); start += MaxRandomPerRequest)
        {
            const size_t count = (std::min)(bits.size() - start, MaxRandomPerRequest);
            std::vector<BYTE> body;
            body.push_back(static_cast<BYTE>(count));
            for (size_t i = start; i < start + count; ++i)
            {
                AppendAddress(body, bits[i].first, bits[i].first.address);
                body.push_back(bits[i].second);
            }

            std::vector<BYTE> reply;
            const LONG result = Request(RandomWrite, BitUnits, body, reply);
            if (result != code::Ok)
            {
                return result;
            }
        }

        for (size_t start = 0; start < words.size(); start += MaxRandomPerRequest)
        {
            const size_t count = (std::min)(words.size() - start, MaxRandomPerRequest);
            std::vector<BYTE> body;
            body.push_back(static_cast<BYTE>(count));
            body.push_back(0);
            for (size_t i = start; i < start + count; ++i)
            {
                AppendAddress(body, words[i].first, words[i].first.address);
                AppendWord(body, words[i].second);
            }

            std::vector<BYTE> reply;
            const LONG result = Request(RandomWrite, WordUnits, body, reply);
            if (result != code::Ok)
            {
                return result;
            }
        }

        return code::Ok;
    }

    LONG Core::ReadDeviceRandom(BSTR list, LONG size, LONG* data)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        std::vector<Device> devices;
        LONG result = ParseList(list, size, devices);
        if (result != code::Ok || data == nullptr)
        {
            return result != code::Ok ? result : code::Size;
        }

        std::vector<DWORD> values;
        result = ReadRandom(devices, values);
        if (result == code::Ok)
        {
            std::transform(values.begin(), values.end(), data, [](DWORD value) { return static_cast<LONG>(value); });
        }

        return result;
    }

    LONG Core::ReadDeviceRandom2(BSTR list, LONG size, SHORT* data)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        std::vector<Device> devices;
        LONG result = ParseList(list, size, devices);
        if (result != code::Ok || data == nullptr)
        {
            return result != code::Ok ? result : code::Size;
        }

        std::vector<DWORD> values;
        result = ReadRandom(devices, values);
        if (result == code::Ok)
        {
            std::transform(values.begin(), values.end(), data, [](DWORD value) { return static_cast<SHORT>(value & 0xFFFFu); });
        }

        return result;
    }

    LONG Core::WriteDeviceRandom(BSTR list, LONG size, LONG* data)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        std::vector<Device> devices;
        const LONG result = ParseList(list, size, devices);
        if (result != code::Ok || data == nullptr)
        {
            return result != code::Ok ? result : code::Size;
        }

        std::vector<DWORD> values(static_cast<size_t>(size));
        std::transform(data, data + size, values.begin(), [](LONG value) { return static_cast<DWORD>(value); });
        return WriteRandom(devices, values);
    }

    LONG Core::WriteDeviceRandom2(BSTR list, LONG size, SHORT* data)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        std::vector<Device> devices;
        const LONG result = ParseList(list, size, devices);
        if (result != code::Ok || data == nullptr)
        {
            return result != code::Ok ? result : code::Size;
        }

        std::vector<DWORD> values(static_cast<size_t>(size));
        std::transform(data, data + size, values.begin(), [](SHORT value) { return static_cast<DWORD>(static_cast<WORD>(value)); });
        return WriteRandom(devices, values);
    }

    LONG Core::ReadOne(const Device& device, DWORD& value)
    {
        Device word = device;
        word.bit = -1;
        std::vector<DWORD> values;
        const LONG result = ReadRandom(std::vector<Device>{ word }, values);
        if (result == code::Ok)
        {
            value = device.bit >= 0 ? (values[0] >> device.bit) & 1u : values[0];
        }

        return result;
    }

    LONG Core::WriteOne(const Device& device, DWORD value)
    {
        if (device.bit < 0)
        {
            return WriteRandom(std::vector<Device>{ device }, std::vector<DWORD>{ value });
        }

        // A bit of a word: read the word, change the bit, write the word back.
        Device word = device;
        word.bit = -1;
        DWORD current = 0;
        const LONG result = ReadOne(word, current);
        if (result != code::Ok)
        {
            return result;
        }

        const DWORD mask = 1u << device.bit;
        const DWORD updated = value != 0 ? (current | mask) : (current & ~mask);
        return WriteRandom(std::vector<Device>{ word }, std::vector<DWORD>{ updated & 0xFFFFu });
    }

    LONG Core::GetDevice(BSTR text, LONG* data)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        Device device;
        LONG result = ParseDevice(text == nullptr ? L"" : text, device);
        if (result != code::Ok)
        {
            if (result == code::NotSupported)
            {
                Log(L"미지원 디바이스: " + device.text);
            }

            return result;
        }

        DWORD value = 0;
        result = ReadOne(device, value);
        if (result == code::Ok && data != nullptr)
        {
            *data = static_cast<LONG>(value);
        }

        return result;
    }

    LONG Core::SetDevice(BSTR text, LONG data)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        Device device;
        const LONG result = ParseDevice(text == nullptr ? L"" : text, device);
        if (result != code::Ok)
        {
            if (result == code::NotSupported)
            {
                Log(L"미지원 디바이스: " + device.text);
            }

            return result;
        }

        return WriteOne(device, static_cast<DWORD>(data));
    }

    LONG Core::GetDevice2(BSTR text, SHORT* data)
    {
        LONG value = 0;
        const LONG result = GetDevice(text, &value);
        if (result == code::Ok && data != nullptr)
        {
            *data = static_cast<SHORT>(value & 0xFFFF);
        }

        return result;
    }

    LONG Core::SetDevice2(BSTR text, SHORT data)
    {
        return SetDevice(text, static_cast<LONG>(static_cast<WORD>(data)));
    }

    LONG Core::GetCpuType(BSTR* name, LONG* cpuCode)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        std::vector<BYTE> reply;
        const LONG result = Request(ReadModel, 0x0000, std::vector<BYTE>(), reply);
        if (result != code::Ok)
        {
            return result;
        }

        if (reply.size() < 18)
        {
            return code::Receive;
        }

        std::wstring model;
        for (size_t i = 0; i < 16 && reply[i] != 0; ++i)
        {
            model.push_back(static_cast<wchar_t>(reply[i]));
        }

        model = Trim(model);
        if (name != nullptr)
        {
            *name = SysAllocString(model.c_str());
        }

        if (cpuCode != nullptr)
        {
            *cpuCode = 0;
            for (const auto& known : CpuCodes)
            {
                if (model.compare(0, wcslen(known.model), known.model) == 0 && (model.size() == wcslen(known.model) || model[wcslen(known.model)] == L'-'))
                {
                    *cpuCode = known.code;
                    break;
                }
            }

            if (*cpuCode == 0)
            {
                Log(L"GetCpuType: MX CPU 코드를 모르는 모델입니다: " + model);
            }
        }

        return code::Ok;
    }

    LONG Core::SetCpuStatus(LONG operation)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        WORD command;
        switch (operation)
        {
            case 0: command = RemoteRun; break;
            case 1: command = RemoteStop; break;
            case 2: command = RemotePause; break;
            default: return code::Size;
        }

        std::vector<BYTE> body;
        AppendWord(body, 0x0001);
        if (command != RemoteStop)
        {
            AppendWord(body, 0x0000);
        }

        std::vector<BYTE> reply;
        return Request(command, 0x0000, body, reply);
    }

    LONG Core::ReadBuffer(LONG, LONG, LONG, SHORT*)
    {
        Lock lock(_lock);
        return _open ? Unsupported(L"ReadBuffer") : code::NotOpen;
    }

    LONG Core::WriteBuffer(LONG, LONG, LONG, SHORT*)
    {
        Lock lock(_lock);
        return _open ? Unsupported(L"WriteBuffer") : code::NotOpen;
    }

    LONG Core::GetClockData(SHORT* year, SHORT* month, SHORT* day, SHORT* dayOfWeek, SHORT* hour, SHORT* minute, SHORT* second)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        // The virtual PLC has no clock of its own: this is the PC's clock plus whatever SetClockData asked for.
        FILETIME file;
        GetSystemTimeAsFileTime(&file);
        ULARGE_INTEGER ticks;
        ticks.LowPart = file.dwLowDateTime;
        ticks.HighPart = file.dwHighDateTime;
        ticks.QuadPart = static_cast<ULONGLONG>(static_cast<LONGLONG>(ticks.QuadPart) + _clockOffset);
        file.dwLowDateTime = ticks.LowPart;
        file.dwHighDateTime = ticks.HighPart;
        FILETIME local;
        FileTimeToLocalFileTime(&file, &local);
        SYSTEMTIME now;
        FileTimeToSystemTime(&local, &now);
        if (year != nullptr) *year = static_cast<SHORT>(now.wYear);
        if (month != nullptr) *month = static_cast<SHORT>(now.wMonth);
        if (day != nullptr) *day = static_cast<SHORT>(now.wDay);
        if (dayOfWeek != nullptr) *dayOfWeek = static_cast<SHORT>(now.wDayOfWeek);
        if (hour != nullptr) *hour = static_cast<SHORT>(now.wHour);
        if (minute != nullptr) *minute = static_cast<SHORT>(now.wMinute);
        if (second != nullptr) *second = static_cast<SHORT>(now.wSecond);
        return code::Ok;
    }

    LONG Core::SetClockData(SHORT year, SHORT month, SHORT day, SHORT, SHORT hour, SHORT minute, SHORT second)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        // Real CPUs take two-digit years in some models. Whatever the caller passed is treated as a full year when it can be.
        SYSTEMTIME wanted = {};
        wanted.wYear = static_cast<WORD>(year < 100 ? 2000 + year : year);
        wanted.wMonth = static_cast<WORD>(month);
        wanted.wDay = static_cast<WORD>(day);
        wanted.wHour = static_cast<WORD>(hour);
        wanted.wMinute = static_cast<WORD>(minute);
        wanted.wSecond = static_cast<WORD>(second);
        FILETIME wantedLocal;
        FILETIME wantedUtc;
        if (!SystemTimeToFileTime(&wanted, &wantedLocal) || !LocalFileTimeToFileTime(&wantedLocal, &wantedUtc))
        {
            return code::Size;
        }

        FILETIME now;
        GetSystemTimeAsFileTime(&now);
        ULARGE_INTEGER a;
        ULARGE_INTEGER b;
        a.LowPart = wantedUtc.dwLowDateTime;
        a.HighPart = wantedUtc.dwHighDateTime;
        b.LowPart = now.dwLowDateTime;
        b.HighPart = now.dwHighDateTime;
        _clockOffset = static_cast<LONGLONG>(a.QuadPart) - static_cast<LONGLONG>(b.QuadPart);
        Log(L"SetClockData: 가상 PLC에는 시계가 없어 이 컨트롤의 시계만 변경합니다.");
        return code::Ok;
    }

    LONG Core::CheckDeviceString(BSTR, LONG, LONG, LONG*, BSTR*, LONG*, LONG*)
    {
        return Unsupported(L"CheckDeviceString");
    }

    LONG Core::GetCpuListOnEther(LONG, LONG, LONG*, LONG*)
    {
        return Unsupported(L"GetCpuListOnEther");
    }

    LONG Core::EntryDeviceStatus(BSTR list, LONG size, LONG monitorCycle, LONG* data)
    {
        Lock lock(_lock);
        if (!_open)
        {
            return code::NotOpen;
        }

        if (_monitor.joinable())
        {
            return code::Size;
        }

        if (size < 1 || size > 20 || monitorCycle < 1 || monitorCycle > 3600 || data == nullptr)
        {
            return code::Size;
        }

        std::vector<Device> devices;
        const LONG result = ParseList(list, size, devices);
        if (result != code::Ok)
        {
            return result;
        }

        _watches.clear();
        for (size_t i = 0; i < devices.size(); ++i)
        {
            Watch watch;
            watch.device = devices[i];
            watch.expected = data[i];
            _watches.push_back(watch);
        }

        _monitorStop = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        _monitor = std::thread([this, monitorCycle] { MonitorLoop(static_cast<DWORD>(monitorCycle) * 1000u); });
        return code::Ok;
    }

    LONG Core::FreeDeviceStatus()
    {
        {
            Lock lock(_lock);
            if (!_open)
            {
                return code::NotOpen;
            }
        }

        StopMonitor();
        return code::Ok;
    }

    void Core::StopMonitor()
    {
        if (_monitor.joinable())
        {
            SetEvent(_monitorStop);
            _monitor.join();
            CloseHandle(_monitorStop);
            _monitorStop = nullptr;
        }
    }

    void Core::MonitorLoop(DWORD cycleMs)
    {
        while (WaitForSingleObject(_monitorStop, cycleMs) == WAIT_TIMEOUT)
        {
            struct Hit
            {
                std::wstring device;
                LONG value;
            };

            std::vector<Hit> hits;
            StatusCallback callback;
            LONG failure = code::Ok;
            {
                Lock lock(_lock);
                if (!_open)
                {
                    return;
                }

                std::vector<Device> devices;
                for (const auto& watch : _watches)
                {
                    devices.push_back(watch.device);
                }

                std::vector<DWORD> values;
                failure = ReadRandom(devices, values);
                if (failure == code::Ok)
                {
                    for (size_t i = 0; i < values.size(); ++i)
                    {
                        // Fires when a condition becomes true, as the manual describes: "every time the status changes".
                        const bool satisfied = static_cast<LONG>(values[i]) == _watches[i].expected;
                        if (satisfied && !_watches[i].satisfied)
                        {
                            hits.push_back({ _watches[i].device.text, static_cast<LONG>(values[i]) });
                        }

                        _watches[i].satisfied = satisfied;
                    }
                }

                callback = _statusCallback;
            }

            if (callback)
            {
                for (const auto& hit : hits)
                {
                    callback(hit.device, hit.value, code::Ok);
                }

                if (failure != code::Ok)
                {
                    callback(std::wstring(), 0, failure);
                }
            }
        }
    }
}
