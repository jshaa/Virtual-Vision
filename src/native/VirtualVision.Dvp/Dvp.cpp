// VirtualVision's stand-in for the DVP2 SDK's DVPCamera64.dll (Do3think DVP2 cameras, such as the DSR8K line scan).
//
// Placed next to a program that drives a DVP2 camera, it is loaded instead of the SDK's DLL, by the SDK's .NET wrapper
// (DVPCameraCS64.dll) and by the program's own DllImports alike. It shows one camera, and its frames are the image files
// of a folder, in natural name order, converted to Mono8, BGR24 or RGB24. In mode=real the kept vendor DLL handles all
// device operations; only processed-frame pixels are replaced. The camera's size, identity, frame id and timing stay real.
//
// Settings come from dvp.vv.ini next to this DLL (key=value, UTF-8); VV_DVP_FRAMES overrides frames.
//   frames=<folder>            images, subfolders included (recursive=false for the top folder only)
//   mode=virtual|real          real forwards to DVPCamera64.dll.vv-original; it never creates synthetic frames
//   sizePolicy=fit|exact       crop/pad to the camera size, or reject different-sized images (real defaults to exact)
//   pattern=*.bmp;*.png        file patterns (default bmp, png, jpg, jpeg, tif, tiff)
//   endpoint=host:port         a VirtualVision text device (tcp.text, server, line framing) that sends the commands below
//   softwareTrigger=next       dvpTriggerFire: next image, repeat the current one, or ignore
//   autoTriggerMs=0            a line trigger every so many ms while acquiring with a line trigger source
//   continuousMs=200           a frame every so many ms while acquiring with the frame trigger off
//   loop=true                  start again from the first image after the last
//   model, friendlyName, serial, originalSerial, userId   the camera's identity (defaults: a DSR8KM)
//
// Commands from the VirtualVision device, one per line, each answered on one line:
//   TRIGGER [n | file]   a pulse on the camera's trigger line: the next image (or the n-th, or that file) is delivered
//                        when acquiring with a line trigger source. "FRAME 3/6 name.bmp", or "NOFRAME <reason>".
//   DISCONNECT           the camera goes offline: lost-connection events, dvpIsOnline false, no camera found.
//   RECONNECT            the camera is online again.
//   FRAMELOST            a frame-lost event.
//   STATUS               "STATUS online=1 open=1 grabbing=1 trigger=line3 images=6 next=2".
// Every delivered frame and every command is written to dvp.vv.log next to this DLL.
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <wincodec.h>
#include <wrl/client.h>

#include <algorithm>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwctype>
#include <deque>
#include <limits>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <unordered_map>
#include <unordered_set>
#include <vector>

namespace
{
    // dvpStatus (DVPCamera.h)
    constexpr int32_t StatusOk = 1;
    constexpr int32_t StatusFailed = 0;
    constexpr int32_t StatusNotSupported = -2;
    constexpr int32_t StatusParameterInvalid = -4;
    constexpr int32_t StatusOutOfBound = -5;
    constexpr int32_t StatusNotStarted = -10;
    constexpr int32_t StatusInvalidHandle = -13;
    constexpr int32_t StatusDenied = -31;
    constexpr int32_t StatusNotExist = -58;
    constexpr int32_t StatusNoDeviceFound = -1100;
    constexpr int32_t StatusDeviceIsOpened = -1102;
    constexpr int32_t StatusDeviceIsDisconnected = -1104;

    constexpr int32_t FormatMono = 0;           // dvpImageFormat::FORMAT_MONO
    constexpr int32_t FormatBgr24 = 10;
    constexpr int32_t FormatRgb24 = 14;
    constexpr int32_t Bits8 = 0;                // dvpBits::BITS_8
    constexpr int32_t StreamMono8 = 30;         // dvpStreamFormat::S_MONO8
    constexpr int32_t StreamBgr24 = 10;
    constexpr int32_t StreamRgb24 = 14;
    constexpr uint64_t MaxFrameBytes = 512ull * 1024 * 1024;
    constexpr int32_t StateStopped = 0;         // dvpStreamState
    constexpr int32_t StateStarted = 2;
    constexpr int32_t EventDisconnected = 2;    // dvpEvent
    constexpr int32_t EventFrameLost = 5;
    constexpr int32_t EventLostConnection = 7;
    constexpr int32_t EventReconnected = 8;
    constexpr int32_t TriggerSoftware = 0;      // dvpTriggerSource; 1..8 are LINE1..LINE8
    constexpr uint32_t CameraHandle = 1;

    struct CameraInfo
    {
        char Vendor[64], Manufacturer[64], Model[64], Family[64], LinkName[64], SensorInfo[64], HardwareVersion[64];
        char FirmwareVersion[64], KernelVersion[64], DscamVersion[64], FriendlyName[64], PortInfo[64], SerialNumber[64];
        char CameraInfoText[128], UserID[128], OriginalSerialNumber[64], reserved[64];
    };
    static_assert(sizeof(CameraInfo) == 1216, "dvpCameraInfo");

    struct Region
    {
        int32_t X, Y, W, H;
        uint32_t reserved[32];
    };

    struct RegionDescr
    {
        int32_t iMinW, iMinH, iMaxW, iMaxH, iStepW, iStepH;
        uint32_t reserved[32];
    };

    struct DoubleDescr
    {
        double fStep, fMin, fMax, fDefault;
        uint32_t reserved[32];
    };

    struct FloatDescr
    {
        float fStep, fMin, fMax, fDefault;
        uint32_t reserved[32];
    };

    struct IntDescr
    {
        int32_t iStep, iMin, iMax, iDefault;
        uint32_t reserved[32];
    };

    struct BufferConfig
    {
        int32_t mode = 1;
        uint32_t uQueueSize = 4;
        bool bDropNew = true, bLite = true;
        uint32_t reserved[32] = {};
    };
    static_assert(sizeof(BufferConfig) == 140 && offsetof(BufferConfig, reserved) == 12, "dvpBufferConfig ABI");

    struct FrameCount
    {
        uint32_t uFrameCount, uFrameDrop, uFrameIgnore, uFrameError, uFrameOK, uFrameOut, uFrameResend, uFrameProc;
        float fFrameRate, fProcRate;
        uint32_t reserved[32];
    };
    static_assert(sizeof(FrameCount) == 168 && sizeof(IntDescr) == 144, "DVP counter/descriptor ABI");

    struct EnumDescr
    {
        int32_t iEnumValue;
        char szEnumName[64];
    };

    struct Frame
    {
        int32_t format;
        int32_t bits;
        uint32_t uBytes;
        int32_t iWidth;
        int32_t iHeight;
        uint64_t uFrameID;
        uint64_t uTimestamp;
        double fExposure;
        float fAGain;
        int32_t position;
        bool bFlipHorizontalState, bFlipVerticalState, bRotateState, bRotateOpposite;
        uint32_t internalFlags;
        uint32_t internalValue;
        uint64_t uTriggerId;
        uint64_t userValue;
        uint64_t pExtra;
        uint32_t reserved[22];
    };
    static_assert(offsetof(Frame, uFrameID) == 24, "dvpFrame");

    using StreamCallback = int32_t (*)(uint32_t handle, int32_t event, void* context, Frame* frame, void* buffer);
    using EventCallback = int32_t (*)(uint32_t handle, int32_t event, void* context, int32_t param, void* variant);

    struct StreamRegistration
    {
        StreamCallback proc;
        int32_t event;
        void* context;
    };

    struct EventRegistration
    {
        EventCallback proc;
        int32_t event;
        void* context;
    };

    enum class Source
    {
        Line,       // TRIGGER from VirtualVision, or autoTriggerMs
        Software,   // dvpTriggerFire
        Continuous, // frame trigger off
    };

    struct Request
    {
        Source source;
        bool repeat;
        std::wstring pick; // empty: the next image
        bool answer;       // VirtualVision waits for a reply
        uint64_t ticket;   // VvDvpCommand waits for this request's answer
        uint64_t generation = 0;
    };

    struct Settings
    {
        std::wstring folder;
        std::wstring frames;
        bool real = false;
        bool exactSize = false;
        bool valid = true;
        std::vector<std::wstring> patterns;
        bool recursive = true;
        std::string endpoint;
        std::string softwareMode = "next";
        int autoTriggerMs = 0;
        int continuousMs = 200;
        bool loop = true;
        std::string model = "DSR8KM";
        std::string friendlyName = "DSR8KM-169.254.92.100";
        std::string serial = "GL81600005255";
        std::string originalSerial;
        std::string userId = "VirtualVision";
    };

    // Everything the camera is, guarded by Gate. Callbacks run outside Gate, under CallbackGate.
    std::mutex Gate;
    std::recursive_mutex CallbackGate;
    std::mutex LogGate;
    std::once_flag Started;
    Settings Config;
    std::vector<std::wstring> Images;
    int Next = 0;
    int Current = -1;
    bool Online = true;
    bool Open = false;
    bool Grabbing = false;
    bool TriggerOn = false;
    int32_t TriggerSource = TriggerSoftware;
    double TriggerDelayUs = 0;
    bool LineTrigger = false;
    int32_t LineTrigSource = 0;
    double Exposure = 100;
    float Gain = 1;
    int32_t AeOperation = 0;
    int32_t TargetFormat = StreamMono8;
    double LineRate = 50000;
    int32_t Width = 8192;
    int32_t Height = 4000;
    int32_t RoiHeight = 4000;
    uint64_t FrameId = 0;
    uint64_t Generation = 0;
    BufferConfig Buffers;
    FrameCount Counts{};
    std::vector<StreamRegistration> StreamCallbacks;
    std::vector<EventRegistration> EventCallbacks;
    std::deque<Request> Requests;
    std::condition_variable RequestsReady;
    std::atomic<SOCKET> Reply{ INVALID_SOCKET };
    uint64_t Tickets = 0;
    std::unordered_map<uint64_t, std::string> TicketAnswers;
    std::unordered_set<uint64_t> TicketWaiters;
    std::condition_variable Answered;
    HMODULE RealModule = nullptr;
    const auto StartTime = std::chrono::steady_clock::now();

    const char* const LineNames[] = { "Line1", "Line2", "Line3", "Line4" };
    const char* const TriggerNames[] = { "Software", "Line1", "Line2", "Line3", "Line4", "Line5", "Line6", "Line7", "Line8" };

    template <typename T, typename... Args>
    int32_t RealCall(const char* name, Args... args)
    {
        if (RealModule == nullptr) return StatusFailed;
        auto address = GetProcAddress(RealModule, name);
        T proc = nullptr;
        static_assert(sizeof proc == sizeof address, "function pointer size");
        memcpy(&proc, &address, sizeof proc);
        return proc == nullptr ? StatusNotSupported : proc(args...);
    }

#define VV_FORWARD_REAL(name, ...) Start(); if (Config.real) return RealCall<decltype(&name)>(#name, __VA_ARGS__)

    std::string Utf8(const std::wstring& text)
    {
        if (text.empty())
        {
            return {};
        }

        int size = WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
        std::string result(static_cast<size_t>(size), '\0');
        WideCharToMultiByte(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), result.data(), size, nullptr, nullptr);
        return result;
    }

    std::wstring Wide(const std::string& text)
    {
        if (text.empty())
        {
            return {};
        }

        int size = MultiByteToWideChar(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), nullptr, 0);
        std::wstring result(static_cast<size_t>(size), L'\0');
        MultiByteToWideChar(CP_UTF8, 0, text.c_str(), static_cast<int>(text.size()), result.data(), size);
        return result;
    }

    std::string Trim(const std::string& text)
    {
        size_t first = text.find_first_not_of(" \t\r\n");
        if (first == std::string::npos)
        {
            return {};
        }

        size_t last = text.find_last_not_of(" \t\r\n");
        return text.substr(first, last - first + 1);
    }

    std::string Lower(std::string text)
    {
        for (char& c : text)
        {
            c = static_cast<char>(tolower(static_cast<unsigned char>(c)));
        }

        return text;
    }

    void Log(const std::string& message)
    {
        SYSTEMTIME now;
        GetLocalTime(&now);
        char stamp[40];
        snprintf(stamp, sizeof stamp, "%04u-%02u-%02u %02u:%02u:%02u.%03u ", now.wYear, now.wMonth, now.wDay, now.wHour, now.wMinute,
            now.wSecond, now.wMilliseconds);
        std::lock_guard<std::mutex> lock(LogGate);
        std::wstring path = Config.folder + L"\\dvp.vv.log";
        HANDLE file = CreateFileW(path.c_str(), FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
        if (file == INVALID_HANDLE_VALUE)
        {
            return; // A log that cannot be written must not stop acquisition.
        }

        std::string line = stamp + message + "\r\n";
        DWORD written = 0;
        WriteFile(file, line.data(), static_cast<DWORD>(line.size()), &written, nullptr);
        CloseHandle(file);
    }

    std::wstring DllFolder()
    {
        HMODULE module = nullptr;
        GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&DllFolder), &module);
        wchar_t path[MAX_PATH * 4];
        DWORD length = GetModuleFileNameW(module, path, static_cast<DWORD>(std::size(path)));
        std::wstring full(path, length);
        size_t slash = full.find_last_of(L"\\/");
        return slash == std::wstring::npos ? L"." : full.substr(0, slash);
    }

    // Orders names with numbers compared as numbers: 2.bmp before 10.bmp, "OK (2)" before "OK (10)".
    bool NaturalLess(const std::wstring& x, const std::wstring& y)
    {
        size_t i = 0, j = 0;
        while (i < x.size() && j < y.size())
        {
            if (iswdigit(x[i]) && iswdigit(y[j]))
            {
                size_t si = i, sj = j;
                while (i < x.size() && iswdigit(x[i]))
                {
                    i++;
                }

                while (j < y.size() && iswdigit(y[j]))
                {
                    j++;
                }

                std::wstring a = x.substr(si, i - si), b = y.substr(sj, j - sj);
                a.erase(0, std::min(a.find_first_not_of(L'0'), a.size()));
                b.erase(0, std::min(b.find_first_not_of(L'0'), b.size()));
                if (a.size() != b.size())
                {
                    return a.size() < b.size();
                }

                if (a != b)
                {
                    return a < b;
                }
            }
            else
            {
                wchar_t c = towupper(x[i]), d = towupper(y[j]);
                if (c != d)
                {
                    return c < d;
                }

                i++;
                j++;
            }
        }

        const auto a = x.size() - i, b = y.size() - j;
        return a != b ? a < b : x < y;
    }

    // A file name pattern with * and ?, ignoring case.
    bool PathMatch(const std::wstring& name, const std::wstring& pattern)
    {
        size_t n = 0, p = 0, star = std::wstring::npos, mark = 0;
        while (n < name.size())
        {
            if (p < pattern.size() && (pattern[p] == L'?' || towupper(pattern[p]) == towupper(name[n])))
            {
                n++;
                p++;
            }
            else if (p < pattern.size() && pattern[p] == L'*')
            {
                star = p++;
                mark = n;
            }
            else if (star != std::wstring::npos)
            {
                p = star + 1;
                n = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.size() && pattern[p] == L'*')
        {
            p++;
        }

        return p == pattern.size();
    }

    void Collect(const std::wstring& directory, const std::wstring& relative, std::vector<std::wstring>& names)
    {
        WIN32_FIND_DATAW entry;
        HANDLE find = FindFirstFileW((directory + L"\\*").c_str(), &entry);
        if (find == INVALID_HANDLE_VALUE)
        {
            return;
        }

        do
        {
            std::wstring name = entry.cFileName;
            if (name == L"." || name == L"..")
            {
                continue;
            }

            std::wstring path = relative.empty() ? name : relative + L"\\" + name;
            if (entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)
            {
                if (Config.recursive && !(entry.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT))
                {
                    Collect(directory + L"\\" + name, path, names);
                }

                continue;
            }

            for (const auto& pattern : Config.patterns)
            {
                if (PathMatch(name, pattern))
                {
                    names.push_back(path);
                    break;
                }
            }
        } while (FindNextFileW(find, &entry));

        FindClose(find);
    }

    void ReadSettings()
    {
        bool sizePolicySet = false;
        Config.folder = DllFolder();
        FILE* file = nullptr;
        if (_wfopen_s(&file, (Config.folder + L"\\dvp.vv.ini").c_str(), L"rb") == 0 && file != nullptr)
        {
            std::string text;
            char buffer[4096];
            size_t read;
            while ((read = fread(buffer, 1, sizeof buffer, file)) > 0)
            {
                text.append(buffer, read);
            }

            fclose(file);
            if (text.size() >= 3 && static_cast<unsigned char>(text[0]) == 0xEF && static_cast<unsigned char>(text[1]) == 0xBB
                && static_cast<unsigned char>(text[2]) == 0xBF)
            {
                text.erase(0, 3);
            }

            size_t start = 0;
            while (start < text.size())
            {
                size_t end = text.find('\n', start);
                std::string line = Trim(text.substr(start, end == std::string::npos ? std::string::npos : end - start));
                start = end == std::string::npos ? text.size() : end + 1;
                size_t equals = line.find('=');
                if (line.empty() || line[0] == ';' || line[0] == '#' || equals == std::string::npos || equals == 0)
                {
                    continue;
                }

                std::string key = Lower(Trim(line.substr(0, equals)));
                std::string value = Trim(line.substr(equals + 1));
                if (value.empty())
                {
                    continue;
                }

                if (key == "frames") Config.frames = Wide(value);
                else if (key == "mode") { Config.real = Lower(value) == "real"; if (Lower(value) != "real" && Lower(value) != "virtual") Config.valid = false; }
                else if (key == "sizepolicy") { Config.exactSize = Lower(value) == "exact"; sizePolicySet = true; if (Lower(value) != "exact" && Lower(value) != "fit") Config.valid = false; }
                else if (key == "pattern")
                {
                    std::string piece;
                    for (char c : value + ";")
                    {
                        if (c == ';' || c == ',')
                        {
                            if (!Trim(piece).empty()) Config.patterns.push_back(Wide(Trim(piece)));
                            piece.clear();
                        }
                        else
                        {
                            piece += c;
                        }
                    }
                }
                else if (key == "recursive") Config.recursive = Lower(value) != "false";
                else if (key == "endpoint") Config.endpoint = value;
                else if (key == "softwaretrigger") Config.softwareMode = Lower(value);
                else if (key == "autotriggerms") Config.autoTriggerMs = atoi(value.c_str());
                else if (key == "continuousms") Config.continuousMs = std::max(10, atoi(value.c_str()));
                else if (key == "loop") Config.loop = Lower(value) != "false";
                else if (key == "model") Config.model = value;
                else if (key == "friendlyname") Config.friendlyName = value;
                else if (key == "serial") Config.serial = value;
                else if (key == "originalserial") Config.originalSerial = value;
                else if (key == "userid") Config.userId = value;
            }
        }

        if (Config.real && !sizePolicySet) Config.exactSize = true;
        wchar_t frames[MAX_PATH * 4];
        DWORD length = GetEnvironmentVariableW(L"VV_DVP_FRAMES", frames, static_cast<DWORD>(std::size(frames)));
        if (length > 0 && length < std::size(frames))
        {
            Config.frames.assign(frames, length);
        }

        while (!Config.frames.empty() && (Config.frames.back() == L'\\' || Config.frames.back() == L'/'))
        {
            Config.frames.pop_back();
        }

        if (Config.patterns.empty())
        {
            Config.patterns = { L"*.bmp", L"*.png", L"*.jpg", L"*.jpeg", L"*.tif", L"*.tiff" };
        }

        if (!Config.frames.empty())
        {
            Collect(Config.frames, L"", Images);
            std::sort(Images.begin(), Images.end(), NaturalLess);
        }
    }

    bool ImageLayout(int32_t width, int32_t height, int32_t format, UINT& stride, size_t& bytes)
    {
        if (width <= 0 || height <= 0 || (format != FormatMono && format != FormatBgr24 && format != FormatRgb24)) return false;
        const uint64_t row = static_cast<uint64_t>(width) * (format == FormatMono ? 1u : 3u);
        const uint64_t total = row * static_cast<uint64_t>(height);
        if (total > MaxFrameBytes || row > UINT_MAX || total > UINT_MAX) return false;
        stride = static_cast<UINT>(row);
        bytes = static_cast<size_t>(total);
        return true;
    }

    // Packed rows, no rescaling: calibrated pixel distances remain unchanged.
    bool LoadImage(IWICImagingFactory* factory, const std::wstring& path, int32_t width, int32_t height, int32_t format, std::vector<uint8_t>& pixels,
        UINT& sourceWidth, UINT& sourceHeight)
    {
        UINT stride = 0;
        size_t bytes = 0;
        if (!ImageLayout(width, height, format, stride, bytes)) return false;
        Microsoft::WRL::ComPtr<IWICBitmapDecoder> decoder;
        Microsoft::WRL::ComPtr<IWICBitmapFrameDecode> frame;
        Microsoft::WRL::ComPtr<IWICFormatConverter> converter;
        bool ok = false;
        if (SUCCEEDED(factory->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnDemand, decoder.GetAddressOf()))
            && SUCCEEDED(decoder->GetFrame(0, frame.GetAddressOf())) && SUCCEEDED(frame->GetSize(&sourceWidth, &sourceHeight))
            && (!Config.exactSize || (sourceWidth == static_cast<UINT>(width) && sourceHeight == static_cast<UINT>(height)))
            && SUCCEEDED(factory->CreateFormatConverter(converter.GetAddressOf()))
            && SUCCEEDED(converter->Initialize(frame.Get(), format == FormatMono ? GUID_WICPixelFormat8bppGray :
                format == FormatBgr24 ? GUID_WICPixelFormat24bppBGR : GUID_WICPixelFormat24bppRGB,
                WICBitmapDitherTypeNone, nullptr, 0, WICBitmapPaletteTypeCustom)))
        {
            pixels.assign(bytes, 0);
            UINT copyWidth = std::min<UINT>(sourceWidth, static_cast<UINT>(width));
            UINT copyHeight = std::min<UINT>(sourceHeight, static_cast<UINT>(height));
            if (copyWidth > 0 && copyHeight > 0)
            {
                WICRect rect{ 0, 0, static_cast<INT>(copyWidth), static_cast<INT>(copyHeight) };
                ok = SUCCEEDED(converter->CopyPixels(&rect, stride, static_cast<UINT>(pixels.size()), pixels.data()));
            }
        }

        return ok;
    }

    // The first image's size becomes the camera's sensor width and default frame height.
    void MeasureFirstImage()
    {
        if (Images.empty())
        {
            return;
        }

        std::wstring path = Config.frames + L"\\" + Images[0];
        std::thread([&path] {
            if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED)))
            {
                return;
            }

            IWICImagingFactory* factory = nullptr;
            if (SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory))))
            {
                IWICBitmapDecoder* decoder = nullptr;
                IWICBitmapFrameDecode* frame = nullptr;
                UINT w = 0, h = 0;
                if (SUCCEEDED(factory->CreateDecoderFromFilename(path.c_str(), nullptr, GENERIC_READ, WICDecodeMetadataCacheOnDemand, &decoder))
                    && SUCCEEDED(decoder->GetFrame(0, &frame)) && SUCCEEDED(frame->GetSize(&w, &h)) && w > 0 && w <= INT32_MAX && h > 0)
                {
                    Width = static_cast<int32_t>(w);
                    Height = RoiHeight = static_cast<int32_t>(std::min<UINT>(h, 65535));
                }

                if (frame) frame->Release();
                if (decoder) decoder->Release();
                factory->Release();
            }

            CoUninitialize();
        }).join();
    }

    void Send(SOCKET socket, const std::string& text)
    {
        if (socket == INVALID_SOCKET)
        {
            return;
        }

        std::string line = text + "\r\n";
        send(socket, line.data(), static_cast<int>(line.size()), 0);
    }

    void Answer(const Request& request, const std::string& text)
    {
        if (request.answer)
        {
            Send(Reply.load(), text);
        }

        if (request.ticket != 0)
        {
            {
                std::lock_guard<std::mutex> lock(Gate);
                if (TicketWaiters.find(request.ticket) != TicketWaiters.end()) TicketAnswers[request.ticket] = text;
            }

            Answered.notify_all();
        }
    }

    void Enqueue(Request request)
    {
        std::vector<Request> discarded;
        {
            std::lock_guard<std::mutex> lock(Gate);
            request.generation = Generation;
            const size_t capacity = Buffers.mode == 0 ? 1u : Buffers.uQueueSize;
            if (Requests.size() >= capacity)
            {
                ++Counts.uFrameCount;
                ++Counts.uFrameDrop;
                if (Buffers.bDropNew) discarded.push_back(std::move(request));
                else { discarded.push_back(std::move(Requests.front())); Requests.pop_front(); Requests.push_back(std::move(request)); }
            }
            else Requests.push_back(std::move(request));
        }
        for (const auto& item : discarded) Answer(item, "NOFRAME buffer full");
        RequestsReady.notify_one();
    }

    const char* SourceName(Source source)
    {
        return source == Source::Line ? "line" : source == Source::Software ? "software" : "continuous";
    }

    // Picks the image a trigger delivers and moves the sequence on; -1 when there is none. Called under Gate.
    int Choose(const Request& request)
    {
        if (Images.empty())
        {
            return -1;
        }

        if (request.repeat)
        {
            return Current >= 0 ? Current : 0;
        }

        int index;
        if (request.pick.empty())
        {
            if (Next >= static_cast<int>(Images.size()))
            {
                if (!Config.loop)
                {
                    return -1;
                }

                Next = 0;
                Log("all images delivered; starting again from the first");
            }

            index = Next;
        }
        else if (std::all_of(request.pick.begin(), request.pick.end(), iswdigit))
        {
            uint64_t number = 0;
            for (wchar_t digit : request.pick)
            {
                if (digit < L'0' || digit > L'9' || number > Images.size()) return -1;
                number = number * 10 + static_cast<unsigned>(digit - L'0');
            }
            index = number > 0 && number <= Images.size() ? static_cast<int>(number - 1) : -1;
        }
        else
        {
            std::wstring wanted = request.pick;
            std::replace(wanted.begin(), wanted.end(), L'/', L'\\');
            index = -1;
            for (size_t i = 0; i < Images.size(); i++)
            {
                std::wstring name = Images[i];
                size_t slash = name.find_last_of(L'\\');
                std::wstring file = slash == std::wstring::npos ? name : name.substr(slash + 1);
                if (_wcsicmp(name.c_str(), wanted.c_str()) == 0 || _wcsicmp(file.c_str(), wanted.c_str()) == 0)
                {
                    index = static_cast<int>(i);
                    break;
                }
            }
        }

        if (index < 0 || index >= static_cast<int>(Images.size()))
        {
            return -1;
        }

        Current = index;
        Next = index + 1;
        return index;
    }

    // Why a trigger from this source delivers nothing now, or empty when it delivers. Called under Gate.
    std::string Refusal(Source source)
    {
        if (!Online) return "camera offline";
        if (!Open) return "camera not open";
        if (!Grabbing) return "not grabbing";
        switch (source)
        {
        case Source::Line:
            if (!TriggerOn) return "frame trigger off";
            if (TriggerSource == TriggerSoftware) return "trigger source is software";
            return {};
        case Source::Software:
            return TriggerOn && TriggerSource == TriggerSoftware ? std::string() : std::string("trigger source is not software");
        default:
            return TriggerOn ? std::string("frame trigger on") : std::string();
        }
    }

    // A fault in the program's handler must not end acquisition. No C++ objects here, so __try is allowed.
    int32_t CallStream(const StreamRegistration& receiver, Frame* frame, void* pixels)
    {
        __try
        {
            return receiver.proc(CameraHandle, receiver.event, receiver.context, frame, pixels);
        }
        __except (EXCEPTION_EXECUTE_HANDLER)
        {
            return 0;
        }
    }

    #include "DvpReal.inc"

    void Deliverer()
    {
        CoInitializeEx(nullptr, COINIT_MULTITHREADED);
        IWICImagingFactory* factory = nullptr;
        CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&factory));
        int cachedIndex = -1;
        int32_t cachedWidth = 0, cachedHeight = 0, cachedFormat = -1;
        std::vector<uint8_t> pixels;
        UINT sourceWidth = 0, sourceHeight = 0;
        for (;;)
        {
            Request request;
            {
                std::unique_lock<std::mutex> lock(Gate);
                RequestsReady.wait(lock, [] { return !Requests.empty(); });
                request = std::move(Requests.front());
                Requests.pop_front();
            }

            if (request.source == Source::Software && Config.softwareMode == "ignore")
            {
                Log("software trigger ignored");
                continue;
            }

            std::unique_lock<std::recursive_mutex> callbacks(CallbackGate);
            std::vector<StreamRegistration> receivers;
            int index;
            int32_t width, height, format;
            double exposure, delayUs;
            float gain;
            std::string refusal;
            {
                std::lock_guard<std::mutex> lock(Gate);
                refusal = request.generation != Generation ? "acquisition changed" : Refusal(request.source);
                index = refusal.empty() ? Choose(request) : -1;
                if (refusal.empty() && index < 0)
                {
                    refusal = "no image";
                    ++Counts.uFrameCount;
                    ++Counts.uFrameError;
                }

                receivers = StreamCallbacks;
                width = Width;
                format = TargetFormat == StreamMono8 ? FormatMono : TargetFormat == StreamBgr24 ? FormatBgr24 : FormatRgb24;
                height = RoiHeight;
                exposure = Exposure;
                gain = Gain;
                delayUs = TriggerDelayUs;
            }

            if (!refusal.empty())
            {
                callbacks.unlock();
                if (request.source != Source::Continuous)
                {
                    Log(std::string("trigger (") + SourceName(request.source) + (request.pick.empty() ? std::string() : " " + Utf8(request.pick))
                        + ") ignored: " + refusal);
                }

                Answer(request, "NOFRAME " + refusal);
                continue;
            }

            if (request.source != Source::Continuous && delayUs > 0)
            {
                std::unique_lock<std::mutex> lock(Gate);
                RequestsReady.wait_for(lock, std::chrono::microseconds(static_cast<long long>(delayUs)), [&request] {
                    return request.generation != Generation || !Grabbing;
                });
            }

            {
                std::lock_guard<std::mutex> lock(Gate);
                if (request.generation != Generation || !Grabbing)
                {
                    callbacks.unlock();
                    // Answer takes Gate as well, so call it after leaving this scope.
                    refusal = "acquisition changed";
                }
            }
            if (!refusal.empty()) { Answer(request, "NOFRAME " + refusal); continue; }

            if (index != cachedIndex || width != cachedWidth || height != cachedHeight || format != cachedFormat)
            {
                bool loaded = false;
                try { loaded = factory != nullptr && LoadImage(factory, Config.frames + L"\\" + Images[static_cast<size_t>(index)], width, height, format, pixels, sourceWidth, sourceHeight); }
                catch (const std::exception& error) { Log(std::string("image decode failed: ") + error.what()); }
                if (!loaded)
                {
                    cachedIndex = -1;
                    { std::lock_guard<std::mutex> lock(Gate); ++Counts.uFrameCount; ++Counts.uFrameError; }
                    callbacks.unlock();
                    Log("cannot read " + Utf8(Images[static_cast<size_t>(index)]));
                    Answer(request, "NOFRAME cannot read " + Utf8(Images[static_cast<size_t>(index)]));
                    continue;
                }

                cachedIndex = index;
                cachedWidth = width;
                cachedHeight = height;
                cachedFormat = format;
            }

            Frame frame{};
            frame.format = format;
            frame.bits = Bits8;
            frame.uBytes = static_cast<uint32_t>(pixels.size());
            frame.iWidth = width;
            frame.iHeight = height;
            {
                std::lock_guard<std::mutex> lock(Gate);
                if (request.generation != Generation || !Grabbing) refusal = "acquisition changed";
                else { frame.uFrameID = ++FrameId; ++Counts.uFrameCount; ++Counts.uFrameOK; }
            }

            if (!refusal.empty()) { callbacks.unlock(); Answer(request, "NOFRAME " + refusal); continue; }
            frame.uTimestamp = static_cast<uint64_t>(std::chrono::duration_cast<std::chrono::microseconds>(std::chrono::steady_clock::now() - StartTime).count());
            frame.fExposure = exposure;
            frame.fAGain = gain;
            frame.uTriggerId = frame.uFrameID;

            std::string name = Utf8(Images[static_cast<size_t>(index)]);
            char summary[160];
            snprintf(summary, sizeof summary, "FRAME %d/%zu ", index + 1, Images.size());
            std::string note = (static_cast<int32_t>(sourceWidth) != width || static_cast<int32_t>(sourceHeight) != height)
                ? " (image " + std::to_string(sourceWidth) + "x" + std::to_string(sourceHeight) + " fitted)" : std::string();
            Log("frame " + std::to_string(frame.uFrameID) + ": " + std::to_string(index + 1) + "/" + std::to_string(Images.size()) + " " + name + " "
                + std::to_string(width) + "x" + std::to_string(height) + note + " (trigger: " + SourceName(request.source) + ")");
            bool accepted = !receivers.empty();
            for (const auto& receiver : receivers)
            {
                if (CallStream(receiver, &frame, pixels.data()) <= 0)
                {
                    accepted = false;
                    Log("the program's frame callback rejected the frame or raised an exception");
                }
            }

            {
                std::lock_guard<std::mutex> lock(Gate);
                ++Counts.uFrameProc;
                if (!receivers.empty()) ++Counts.uFrameOut;
                if (!accepted) ++Counts.uFrameIgnore;
            }
            callbacks.unlock();
            Answer(request, summary + name);
        }
    }

    void RaiseEvent(int32_t event)
    {
        std::lock_guard<std::recursive_mutex> callbacks(CallbackGate);
        std::vector<EventRegistration> receivers;
        {
            std::lock_guard<std::mutex> lock(Gate);
            if (!Open)
            {
                return;
            }

            for (const auto& registration : EventCallbacks)
            {
                if (registration.event == event)
                {
                    receivers.push_back(registration);
                }
            }
        }

        uint8_t variant[256] = {};
        for (const auto& receiver : receivers)
        {
            receiver.proc(CameraHandle, event, receiver.context, 0, variant);
        }
    }

    std::string Command(const std::string& line)
    {
        std::string text = Trim(line);
        if (Config.real) return Lower(text) == "status" ? "STATUS mode=real images=" + std::to_string(Images.size()) :
            "ERROR real mode accepts camera frames only";
        std::string word = text.substr(0, text.find(' '));
        std::string verb = Lower(word);
        std::string argument = Trim(text.substr(word.size()));
        if (verb == "trigger")
        {
            Log("TRIGGER " + argument);
            Enqueue(Request{ Source::Line, false, Wide(argument), true, 0 });
            return {}; // answered by the deliverer
        }

        if (verb == "disconnect")
        {
            {
                std::lock_guard<std::mutex> lock(Gate);
                Online = false;
                Grabbing = false;
            }

            Log("DISCONNECT: camera offline");
            RaiseEvent(EventLostConnection);
            RaiseEvent(EventDisconnected);
            return "OK DISCONNECT";
        }

        if (verb == "reconnect")
        {
            {
                std::lock_guard<std::mutex> lock(Gate);
                Online = true;
            }

            Log("RECONNECT: camera online");
            RaiseEvent(EventReconnected);
            return "OK RECONNECT";
        }

        if (verb == "framelost")
        {
            Log("FRAMELOST");
            RaiseEvent(EventFrameLost);
            return "OK FRAMELOST";
        }

        if (verb == "status")
        {
            std::lock_guard<std::mutex> lock(Gate);
            std::string trigger = !TriggerOn ? "off" : TriggerSource == TriggerSoftware ? "software" : "line" + std::to_string(TriggerSource);
            return "STATUS online=" + std::to_string(Online) + " open=" + std::to_string(Open) + " grabbing=" + std::to_string(Grabbing)
                + " trigger=" + trigger + " images=" + std::to_string(Images.size()) + " next=" + std::to_string(Next + 1)
                + " queued=" + std::to_string(Requests.size());
        }

        return text.empty() ? std::string() : "ERROR unknown command " + word;
    }

    void Listen()
    {
        size_t colon = Config.endpoint.find_last_of(':');
        if (colon == std::string::npos || colon == 0)
        {
            Log("endpoint " + Config.endpoint + " is not host:port; VirtualVision triggers are off");
            return;
        }

        std::string host = Config.endpoint.substr(0, colon), port = Config.endpoint.substr(colon + 1);
        WSADATA data;
        WSAStartup(MAKEWORD(2, 2), &data);
        bool announced = false;
        for (;;)
        {
            addrinfo hints{};
            hints.ai_family = AF_INET;
            hints.ai_socktype = SOCK_STREAM;
            addrinfo* address = nullptr;
            SOCKET socket = INVALID_SOCKET;
            if (getaddrinfo(host.c_str(), port.c_str(), &hints, &address) == 0)
            {
                socket = ::socket(address->ai_family, address->ai_socktype, address->ai_protocol);
                if (socket != INVALID_SOCKET && connect(socket, address->ai_addr, static_cast<int>(address->ai_addrlen)) != 0)
                {
                    closesocket(socket);
                    socket = INVALID_SOCKET;
                }

                freeaddrinfo(address);
            }

            if (socket == INVALID_SOCKET)
            {
                if (!announced)
                {
                    Log("waiting for VirtualVision at " + Config.endpoint);
                    announced = true;
                }

                Sleep(1000);
                continue;
            }

            BOOL noDelay = TRUE;
            setsockopt(socket, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&noDelay), sizeof noDelay);
            Log("connected to VirtualVision at " + Config.endpoint);
            announced = false;
            Reply.store(socket);
            std::string pending;
            char buffer[1024];
            int read;
            while ((read = recv(socket, buffer, sizeof buffer, 0)) > 0)
            {
                pending.append(buffer, static_cast<size_t>(read));
                size_t end;
                while ((end = pending.find('\n')) != std::string::npos)
                {
                    std::string answer = Command(pending.substr(0, end));
                    pending.erase(0, end + 1);
                    if (!answer.empty())
                    {
                        Send(socket, answer);
                    }
                }
            }

            Reply.store(INVALID_SOCKET);
            closesocket(socket);
            Log("VirtualVision closed the trigger connection");
            Sleep(1000);
        }
    }

    // Free-running frames while the frame trigger is off, and automatic line triggers.
    void Clock()
    {
        auto nextFrame = std::chrono::steady_clock::now();
        auto nextTrigger = nextFrame;
        for (;;)
        {
            std::this_thread::sleep_for(std::chrono::milliseconds(10));
            auto now = std::chrono::steady_clock::now();
            bool continuous, line;
            size_t queued;
            {
                std::lock_guard<std::mutex> lock(Gate);
                continuous = Online && Open && Grabbing && !TriggerOn;
                line = Online && Open && Grabbing && TriggerOn && TriggerSource != TriggerSoftware && Config.autoTriggerMs > 0;
                queued = Requests.size();
            }

            if (continuous && now >= nextFrame && queued == 0)
            {
                nextFrame = now + std::chrono::milliseconds(Config.continuousMs);
                Enqueue(Request{ Source::Continuous, false, {}, false, 0 });
            }

            if (line && now >= nextTrigger)
            {
                nextTrigger = now + std::chrono::milliseconds(Config.autoTriggerMs);
                Enqueue(Request{ Source::Line, false, {}, false, 0 });
            }
        }
    }

    void Start()
    {
        std::call_once(Started, [] {
            ReadSettings();
            if (!Config.valid) { Config.real = true; Log("invalid mode or sizePolicy; device calls are disabled"); return; }
            // Detached virtual workers and SDK callbacks must never point into an unloaded DLL.
            HMODULE pinned = nullptr;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                reinterpret_cast<LPCWSTR>(&DllFolder), &pinned);
            if (Config.real)
            {
                const auto vendor = Config.folder + L"\\DVPCamera64.dll.vv-original";
                RealModule = LoadLibraryExW(vendor.c_str(), nullptr, LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_DEFAULT_DIRS);
                if (RealModule != nullptr && GetProcAddress(RealModule, "VvDvpVersion") != nullptr)
                { FreeLibrary(RealModule); RealModule = nullptr; }
                Log(RealModule ? "mode=real: vendor SDK loaded; processed-frame pixels will be replaced" :
                    "mode=real: original SDK could not be loaded; device calls will fail (no virtual fallback)");
                return;
            }
            MeasureFirstImage();
            Log("start: " + std::to_string(Images.size()) + " images from " + (Config.frames.empty() ? std::string("(no frames setting)") : Utf8(Config.frames))
                + ", camera " + Config.model + " \"" + Config.friendlyName + "\" " + std::to_string(Width) + "x" + std::to_string(Height)
                + ", endpoint " + (Config.endpoint.empty() ? std::string("-") : Config.endpoint) + ", softwareTrigger " + Config.softwareMode
                + ", autoTriggerMs " + std::to_string(Config.autoTriggerMs));
            std::thread(Deliverer).detach();
            std::thread(Clock).detach();
            if (!Config.endpoint.empty())
            {
                std::thread(Listen).detach();
            }
        });
    }

    void Copy(char* target, size_t size, const std::string& text)
    {
        memset(target, 0, size);
        memcpy(target, text.data(), std::min(size - 1, text.size()));
    }

    // The camera must be open with this handle. Called under Gate.
    bool Valid(uint32_t handle)
    {
        return Open && handle == CameraHandle;
    }

    template <typename T>
    int32_t Get(uint32_t handle, T* target, const T& value)
    {
        Start();
        if (target == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        *target = value;
        return StatusOk;
    }

    void Describe(DoubleDescr* descr, double step, double minimum, double maximum, double fallback)
    {
        memset(descr, 0, sizeof *descr);
        descr->fStep = step;
        descr->fMin = minimum;
        descr->fMax = maximum;
        descr->fDefault = fallback;
    }

    bool Named(const char* key, const char* name)
    {
        return key != nullptr && _stricmp(key, name) == 0;
    }
}

extern "C"
{
    const char* VvDvpVersion()
    {
        return "VirtualVision stand-in for DVPCamera64.dll 2";
    }

    int32_t dvpRefresh(uint32_t* count)
    {
        VV_FORWARD_REAL(dvpRefresh, count);
        if (count == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        *count = Online ? 1 : 0;
        return StatusOk;
    }

    int32_t dvpEnum(uint32_t index, CameraInfo* info)
    {
        VV_FORWARD_REAL(dvpEnum, index, info);
        if (info == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Online || index != 0) return StatusNoDeviceFound;
        memset(info, 0, sizeof *info);
        Copy(info->Vendor, sizeof info->Vendor, "VirtualVision");
        Copy(info->Manufacturer, sizeof info->Manufacturer, "VirtualVision (DVP2 stand-in)");
        Copy(info->Model, sizeof info->Model, Config.model);
        Copy(info->Family, sizeof info->Family, "VirtualVision");
        Copy(info->LinkName, sizeof info->LinkName, "VirtualVision");
        Copy(info->SensorInfo, sizeof info->SensorInfo, "image files");
        Copy(info->FriendlyName, sizeof info->FriendlyName, Config.friendlyName);
        Copy(info->PortInfo, sizeof info->PortInfo, "VirtualVision");
        Copy(info->SerialNumber, sizeof info->SerialNumber, Config.serial);
        Copy(info->CameraInfoText, sizeof info->CameraInfoText, "VirtualVision stand-in: frames are image files");
        Copy(info->UserID, sizeof info->UserID, Config.userId);
        Copy(info->OriginalSerialNumber, sizeof info->OriginalSerialNumber, Config.originalSerial.empty() ? Config.serial : Config.originalSerial);
        return StatusOk;
    }

    int32_t dvpOpenByName(const char* name, int32_t mode, uint32_t* handle)
    {
        VV_FORWARD_REAL(dvpOpenByName, name, mode, handle);
        (void)mode;
        Start();
        if (name == nullptr || handle == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Online || (Config.friendlyName != name && Config.serial != name && Config.userId != name))
        {
            Log(std::string("open \"") + name + "\": no such camera" + (Online ? "" : " (offline)"));
            return StatusNoDeviceFound;
        }

        if (Open) return StatusDeviceIsOpened;
        Open = true;
        Grabbing = false;
        *handle = CameraHandle;
        Log(std::string("open \"") + name + "\"");
        return StatusOk;
    }

    int32_t dvpClose(uint32_t handle)
    {
        Start();
        if (Config.real) return CloseReal(handle);
        std::lock_guard<std::recursive_mutex> callbacks(CallbackGate);

        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        Open = false;
        Grabbing = false;
        ++Generation;
        RequestsReady.notify_all();
        StreamCallbacks.clear();
        EventCallbacks.clear();
        Log("close");
        return StatusOk;
    }

    int32_t dvpIsOnline(uint32_t handle, bool* online)
    {
        VV_FORWARD_REAL(dvpIsOnline, handle, online);
        if (online == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        *online = Online;
        return StatusOk;
    }

    int32_t dvpRegisterStreamCallback(uint32_t handle, StreamCallback proc, int32_t event, void* context)
    {
        Start();
        if (Config.real) return RegisterRealStream(handle, proc, event, context);
        if (proc == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        StreamCallbacks.push_back({ proc, event, context });
        return StatusOk;
    }

    int32_t dvpUnregisterStreamCallback(uint32_t handle, StreamCallback proc, int32_t event, void* context)
    {
        Start();
        if (Config.real) return UnregisterRealStream(handle, proc, event, context);
        std::lock_guard<std::recursive_mutex> callbacks(CallbackGate);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        StreamCallbacks.erase(std::remove_if(StreamCallbacks.begin(), StreamCallbacks.end(), [&](const StreamRegistration& r) {
            return r.proc == proc && r.event == event && r.context == context;
        }), StreamCallbacks.end());
        return StatusOk;
    }

    int32_t dvpRegisterEventCallback(uint32_t handle, EventCallback proc, int32_t event, void* context)
    {
        Start();
        if (Config.real) return RegisterRealEvent(handle, proc, event, context, false);
        if (proc == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        EventCallbacks.push_back({ proc, event, context });
        return StatusOk;
    }

    int32_t dvpUnregisterEventCallback(uint32_t handle, EventCallback proc, int32_t event, void* context)
    {
        Start();
        if (Config.real) return RegisterRealEvent(handle, proc, event, context, true);
        std::lock_guard<std::recursive_mutex> callbacks(CallbackGate);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        EventCallbacks.erase(std::remove_if(EventCallbacks.begin(), EventCallbacks.end(), [&](const EventRegistration& r) {
            return r.proc == proc && r.event == event && r.context == context;
        }), EventCallbacks.end());
        return StatusOk;
    }

    int32_t dvpStart(uint32_t handle)
    {
        Start();
        if (Config.real) return StartReal(handle);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (!Online) return StatusDeviceIsDisconnected;
        if (!Grabbing)
        {
            if (Images.empty()) { Log("acquisition refused: no replacement images"); return StatusFailed; }
            Grabbing = true;
            ++Generation;
            Counts = {};
            std::string trigger = !TriggerOn ? "off (free running)" : TriggerSource == TriggerSoftware ? "software" : "line" + std::to_string(TriggerSource);
            Log("grab started, " + std::to_string(Width) + "x" + std::to_string(RoiHeight) + ", frame trigger " + trigger);
        }

        return StatusOk;
    }

    int32_t dvpStop(uint32_t handle)
    {
        VV_FORWARD_REAL(dvpStop, handle);
        {
            std::lock_guard<std::mutex> lock(Gate);
            if (!Valid(handle)) return StatusInvalidHandle;
            if (Grabbing) { Grabbing = false; ++Generation; Log("grab stopped"); }
        }
        RequestsReady.notify_all();
        std::lock_guard<std::recursive_mutex> callbacks(CallbackGate);
        return StatusOk; // No callback from this acquisition can start after return.
    }

    int32_t dvpGetStreamState(uint32_t handle, int32_t* state)
    {
        VV_FORWARD_REAL(dvpGetStreamState, handle, state);
        if (state == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        *state = Grabbing ? StateStarted : StateStopped;
        return StatusOk;
    }

    int32_t dvpTriggerFire(uint32_t handle)
    {
        VV_FORWARD_REAL(dvpTriggerFire, handle);
        {
            std::lock_guard<std::mutex> lock(Gate);
            if (!Valid(handle)) return StatusInvalidHandle;
            if (!Grabbing) return StatusNotStarted;
            if (!TriggerOn || TriggerSource != TriggerSoftware) return StatusDenied;
        }

        Enqueue(Request{ Source::Software, Config.softwareMode == "repeat", {}, false, 0 });
        return StatusOk;
    }

    int32_t dvpGetTriggerState(uint32_t handle, bool* on)
    {
        VV_FORWARD_REAL(dvpGetTriggerState, handle, on);
        return Get(handle, on, TriggerOn);
    }

    int32_t dvpSetTriggerState(uint32_t handle, bool on)
    {
        VV_FORWARD_REAL(dvpSetTriggerState, handle, on);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        TriggerOn = on;
        return StatusOk;
    }

    int32_t dvpGetTriggerSource(uint32_t handle, int32_t* source)
    {
        VV_FORWARD_REAL(dvpGetTriggerSource, handle, source);
        return Get(handle, source, TriggerSource);
    }

    int32_t dvpSetTriggerSource(uint32_t handle, int32_t source)
    {
        VV_FORWARD_REAL(dvpSetTriggerSource, handle, source);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (source < 0 || source > 8) return StatusParameterInvalid;
        TriggerSource = source;
        return StatusOk;
    }

    int32_t dvpGetTriggerDelay(uint32_t handle, double* delay)
    {
        VV_FORWARD_REAL(dvpGetTriggerDelay, handle, delay);
        return Get(handle, delay, TriggerDelayUs);
    }

    int32_t dvpSetTriggerDelay(uint32_t handle, double delay)
    {
        VV_FORWARD_REAL(dvpSetTriggerDelay, handle, delay);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (!(delay >= 0 && delay <= 1000000)) return StatusOutOfBound;
        TriggerDelayUs = delay;
        return StatusOk;
    }

    int32_t dvpGetTriggerDelayDescr(uint32_t handle, DoubleDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetTriggerDelayDescr, handle, descr);
        if (descr == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        Describe(descr, 1, 0, 1000000, 0);
        return StatusOk;
    }

    int32_t dvpGetExposure(uint32_t handle, double* exposure)
    {
        VV_FORWARD_REAL(dvpGetExposure, handle, exposure);
        return Get(handle, exposure, Exposure);
    }

    int32_t dvpSetExposure(uint32_t handle, double exposure)
    {
        VV_FORWARD_REAL(dvpSetExposure, handle, exposure);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (!(exposure >= 1 && exposure <= 1000000)) return StatusOutOfBound;
        Exposure = exposure;
        return StatusOk;
    }

    int32_t dvpGetExposureDescr(uint32_t handle, DoubleDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetExposureDescr, handle, descr);
        if (descr == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        Describe(descr, 1, 1, 1000000, 100);
        return StatusOk;
    }

    int32_t dvpGetAnalogGain(uint32_t handle, float* gain)
    {
        VV_FORWARD_REAL(dvpGetAnalogGain, handle, gain);
        return Get(handle, gain, Gain);
    }

    int32_t dvpSetAnalogGain(uint32_t handle, float gain)
    {
        VV_FORWARD_REAL(dvpSetAnalogGain, handle, gain);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (!(gain >= 1 && gain <= 16)) return StatusOutOfBound;
        Gain = gain;
        return StatusOk;
    }

    int32_t dvpGetAnalogGainDescr(uint32_t handle, FloatDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetAnalogGainDescr, handle, descr);
        if (descr == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        memset(descr, 0, sizeof *descr);
        descr->fStep = 0.1f;
        descr->fMin = 1;
        descr->fMax = 16;
        descr->fDefault = 1;
        return StatusOk;
    }

    int32_t dvpGetAeOperation(uint32_t handle, int32_t* operation)
    {
        VV_FORWARD_REAL(dvpGetAeOperation, handle, operation);
        return Get(handle, operation, AeOperation);
    }

    int32_t dvpSetAeOperation(uint32_t handle, int32_t operation)
    {
        VV_FORWARD_REAL(dvpSetAeOperation, handle, operation);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (operation < 0 || operation > 2) return StatusParameterInvalid;
        AeOperation = operation;
        return StatusOk;
    }

    int32_t dvpGetTargetFormat(uint32_t handle, int32_t* format)
    {
        VV_FORWARD_REAL(dvpGetTargetFormat, handle, format);
        return Get(handle, format, TargetFormat);
    }

    int32_t dvpSetTargetFormat(uint32_t handle, int32_t format)
    {
        VV_FORWARD_REAL(dvpSetTargetFormat, handle, format);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (format != StreamMono8 && format != StreamBgr24 && format != StreamRgb24)
        {
            Log("target format " + std::to_string(format) + " refused: use Mono8, BGR24 or RGB24");
            return StatusNotSupported;
        }

        if (Grabbing) return StatusDenied;
        TargetFormat = format;
        return StatusOk;
    }

    int32_t dvpGetRoi(uint32_t handle, Region* roi)
    {
        VV_FORWARD_REAL(dvpGetRoi, handle, roi);
        if (roi == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        memset(roi, 0, sizeof *roi);
        roi->W = Width;
        roi->H = RoiHeight;
        return StatusOk;
    }

    int32_t dvpSetRoi(uint32_t handle, Region roi)
    {
        VV_FORWARD_REAL(dvpSetRoi, handle, roi);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (Grabbing) return StatusDenied;
        if (roi.X != 0 || roi.Y != 0 || roi.W != Width || roi.H < 1 || roi.H > 65535) return StatusOutOfBound;
        UINT stride = 0;
        size_t bytes = 0;
        if (!ImageLayout(roi.W, roi.H, TargetFormat == StreamMono8 ? FormatMono : FormatBgr24, stride, bytes)) return StatusOutOfBound;
        RoiHeight = roi.H;
        return StatusOk;
    }

    int32_t dvpGetRoiDescr(uint32_t handle, RegionDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetRoiDescr, handle, descr);
        if (descr == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        memset(descr, 0, sizeof *descr);
        descr->iMinW = descr->iMaxW = Width;
        descr->iMinH = 1;
        descr->iMaxH = 65535;
        descr->iStepW = 1;
        descr->iStepH = 1;
        return StatusOk;
    }

    int32_t dvpGetLineRate(uint32_t handle, double* rate)
    {
        VV_FORWARD_REAL(dvpGetLineRate, handle, rate);
        return Get(handle, rate, LineRate);
    }

    int32_t dvpSetLineRate(uint32_t handle, double rate)
    {
        VV_FORWARD_REAL(dvpSetLineRate, handle, rate);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (!(rate >= 1000 && rate <= 200000)) return StatusOutOfBound;
        LineRate = rate;
        return StatusOk;
    }

    int32_t dvpGetLineRateDescr(uint32_t handle, DoubleDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetLineRateDescr, handle, descr);
        if (descr == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        Describe(descr, 1, 1000, 200000, 50000);
        return StatusOk;
    }

    int32_t dvpGetBoolValue(uint32_t handle, const char* key, bool* value)
    {
        VV_FORWARD_REAL(dvpGetBoolValue, handle, key, value);
        if (value == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (!Named(key, "LineTrigEnable")) return StatusNotExist;
        *value = LineTrigger;
        return StatusOk;
    }

    int32_t dvpSetBoolValue(uint32_t handle, const char* key, bool value)
    {
        VV_FORWARD_REAL(dvpSetBoolValue, handle, key, value);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (!Named(key, "LineTrigEnable")) return StatusNotExist;
        LineTrigger = value;
        return StatusOk;
    }

    int32_t dvpGetEnumValue(uint32_t handle, const char* key, uint32_t* current, uint32_t values[64], uint32_t* count)
    {
        VV_FORWARD_REAL(dvpGetEnumValue, handle, key, current, values, count);
        if (current == nullptr || values == nullptr || count == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        uint32_t total;
        if (Named(key, "TriggerSource"))
        {
            total = static_cast<uint32_t>(std::size(TriggerNames));
            *current = static_cast<uint32_t>(TriggerSource);
        }
        else if (Named(key, "LineTrigSource"))
        {
            total = static_cast<uint32_t>(std::size(LineNames));
            *current = static_cast<uint32_t>(LineTrigSource);
        }
        else
        {
            return StatusNotExist;
        }

        for (uint32_t i = 0; i < total && i < 64; i++)
        {
            values[i] = i;
        }

        *count = std::min<uint32_t>(total, 64);
        return StatusOk;
    }

    int32_t dvpGetEnumDescr(uint32_t handle, const char* key, uint32_t index, EnumDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetEnumDescr, handle, key, index, descr);
        if (descr == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        const char* const* names;
        size_t total;
        if (Named(key, "TriggerSource"))
        {
            names = TriggerNames;
            total = std::size(TriggerNames);
        }
        else if (Named(key, "LineTrigSource"))
        {
            names = LineNames;
            total = std::size(LineNames);
        }
        else
        {
            return StatusNotExist;
        }

        if (index >= total) return StatusOutOfBound;
        memset(descr, 0, sizeof *descr);
        descr->iEnumValue = static_cast<int32_t>(index);
        Copy(descr->szEnumName, sizeof descr->szEnumName, names[index]);
        return StatusOk;
    }

    int32_t dvpGetEnumNameValue(uint32_t handle, const char* key, uint32_t index, EnumDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetEnumNameValue, handle, key, index, descr);
        return dvpGetEnumDescr(handle, key, index, descr);
    }

    int32_t dvpSetEnumValueByString(uint32_t handle, const char* key, const char* value)
    {
        VV_FORWARD_REAL(dvpSetEnumValueByString, handle, key, value);
        if (value == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (Named(key, "LineTrigSource"))
        {
            for (size_t i = 0; i < std::size(LineNames); i++)
            {
                if (_stricmp(LineNames[i], value) == 0)
                {
                    LineTrigSource = static_cast<int32_t>(i);
                    return StatusOk;
                }
            }

            return StatusParameterInvalid;
        }

        if (Named(key, "TriggerSource"))
        {
            for (size_t i = 0; i < std::size(TriggerNames); i++)
            {
                if (_stricmp(TriggerNames[i], value) == 0)
                {
                    TriggerSource = static_cast<int32_t>(i);
                    return StatusOk;
                }
            }

            return StatusParameterInvalid;
        }

        return StatusNotExist;
    }

    int32_t dvpGetBufferConfig(uint32_t handle, BufferConfig* config)
    {
        VV_FORWARD_REAL(dvpGetBufferConfig, handle, config);
        return Get(handle, config, Buffers);
    }

    int32_t dvpSetBufferConfig(uint32_t handle, BufferConfig config)
    {
        VV_FORWARD_REAL(dvpSetBufferConfig, handle, config);
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        if (Grabbing) return StatusDenied;
        if ((config.mode != 0 && config.mode != 1) || config.uQueueSize < 1 || config.uQueueSize > 64) return StatusOutOfBound;
        memset(config.reserved, 0, sizeof config.reserved);
        Buffers = config;
        return StatusOk;
    }

    int32_t dvpGetBufferQueueSizeDescr(uint32_t handle, IntDescr* descr)
    {
        VV_FORWARD_REAL(dvpGetBufferQueueSizeDescr, handle, descr);
        if (descr == nullptr) return StatusParameterInvalid;
        std::lock_guard<std::mutex> lock(Gate);
        if (!Valid(handle)) return StatusInvalidHandle;
        memset(descr, 0, sizeof *descr);
        descr->iStep = 1; descr->iMin = 1; descr->iMax = 64; descr->iDefault = 4;
        return StatusOk;
    }

    int32_t dvpGetFrameCount(uint32_t handle, FrameCount* counts)
    {
        VV_FORWARD_REAL(dvpGetFrameCount, handle, counts);
        return Get(handle, counts, Counts);
    }

    // For tests and tools: the same commands VirtualVision sends, answered the same way. TRIGGER waits for its frame.
    int32_t VvDvpCommand(const char* line, char* answer, uint32_t size)
    {
        Start();
        if (line == nullptr || answer == nullptr || size == 0) return StatusParameterInvalid;
        std::string text = Trim(line);
        if (Config.real) { Copy(answer, size, Command(text)); return StatusOk; }
        std::string reply;
        if (Lower(text.substr(0, text.find(' '))) == "trigger")
        {
            uint64_t ticket;
            {
                std::lock_guard<std::mutex> lock(Gate);
                ticket = ++Tickets;
                TicketWaiters.insert(ticket);
            }

            Enqueue(Request{ Source::Line, false, Wide(Trim(text.substr(7))), false, ticket });
            std::unique_lock<std::mutex> lock(Gate);
            const bool received = Answered.wait_for(lock, std::chrono::seconds(30), [ticket] { return TicketAnswers.find(ticket) != TicketAnswers.end(); });
            reply = received ? std::move(TicketAnswers.at(ticket)) : std::string("NOFRAME timeout");
            TicketAnswers.erase(ticket);
            TicketWaiters.erase(ticket);
        }
        else
        {
            reply = Command(text);
        }

        Copy(answer, size, reply);
        return StatusOk;
    }
}
