// The behavior of an MX Component control, without any COM class around it.
//
// Device access is translated to MC protocol (3E binary) and sent to the virtual PLC, so the virtual PLC stays the single
// owner of device memory and fault injection applies here too. Error codes and value formats follow the MX Component
// reference manual (SH-082395ENG); codes the manual does not settle were read from the installed product.
#pragma once

#include <winsock2.h>
#include <windows.h>
#include <oaidl.h>

#include <atomic>
#include <functional>
#include <map>
#include <string>
#include <thread>
#include <vector>

namespace mx
{
    /// <summary>Return codes of MX Component functions.</summary>
    namespace code
    {
        constexpr LONG Ok = 0;
        constexpr LONG StationNotConfigured = static_cast<LONG>(0xF0000002);
        constexpr LONG AlreadyOpen = static_cast<LONG>(0xF0000003);
        constexpr LONG NotOpen = static_cast<LONG>(0xF0000004);
        constexpr LONG NotSupported = static_cast<LONG>(0xF0000007);
        constexpr LONG DeviceName = 0x01802001;
        constexpr LONG DeviceNumber = 0x01802002;
        constexpr LONG Size = 0x01802005;
        constexpr LONG Connection = 0x01808008;
        constexpr LONG Receive = 0x01808301;
        constexpr LONG Timeout = 0x0180840B;
        constexpr LONG CpuEndCodeBase = 0x010A0000;
    }

    /// <summary>One parsed device string, such as "D100", "X1F" or "K4M0".</summary>
    struct Device
    {
        std::wstring text;
        BYTE code = 0;
        bool isBit = false;
        DWORD address = 0;

        /// <summary>K-digit count (1 to 8) on a bit device, 0 when there is none.</summary>
        int digits = 0;

        /// <summary>A bit of a word device ("D100.F", bit 0 to F in hexadecimal), -1 when the whole word is meant.</summary>
        int bit = -1;
    };

    /// <summary>Parses a device string.</summary>
    /// <param name="text">The string the caller passed.</param>
    /// <param name="device">The result.</param>
    /// <returns>code::Ok, code::DeviceName, code::DeviceNumber or code::NotSupported.</returns>
    LONG ParseDevice(const std::wstring& text, Device& device);

    /// <summary>Splits a list separated by line feeds. A trailing line feed is allowed.</summary>
    /// <param name="list">The list.</param>
    /// <returns>The entries.</returns>
    std::vector<std::wstring> SplitDeviceList(const std::wstring& list);

    /// <summary>Where a control connects, read from mxshim.ini.</summary>
    struct Settings
    {
        std::wstring host = L"127.0.0.1";
        int port = 5000;
        DWORD timeoutMs = 0;
    };

    /// <summary>Appends a line to the shim's log file. Failures are ignored: logging must never break the caller.</summary>
    /// <param name="message">The line.</param>
    void Log(const std::wstring& message);

    /// <summary>A live device condition hit, delivered to the control's event sinks.</summary>
    using StatusCallback = std::function<void(const std::wstring& device, LONG value, LONG returnCode)>;

    /// <summary>The state of one control instance. All functions are safe to call from any thread.</summary>
    class Core
    {
    public:
        /// <summary>Creates the core.</summary>
        /// <param name="programType">True for ActProgType, which is addressed by properties instead of a station number.</param>
        explicit Core(bool programType);
        ~Core();

        Core(const Core&) = delete;
        Core& operator=(const Core&) = delete;

        /// <summary>Sets where OnDeviceStatus conditions are reported.</summary>
        /// <param name="callback">The callback; it may be called on the monitoring thread.</param>
        void SetStatusCallback(StatusCallback callback);

        HRESULT GetProperty(const wchar_t* name, LONG* value);
        HRESULT SetProperty(const wchar_t* name, LONG value);
        HRESULT GetProperty(const wchar_t* name, BSTR* value);
        HRESULT SetProperty(const wchar_t* name, BSTR value);

        LONG Open();
        LONG Close();
        LONG Connect();
        LONG Disconnect();
        LONG CheckControl();
        LONG GetCpuType(BSTR* name, LONG* cpuCode);
        LONG SetCpuStatus(LONG operation);
        LONG ReadDeviceBlock(BSTR device, LONG size, LONG* data);
        LONG WriteDeviceBlock(BSTR device, LONG size, LONG* data);
        LONG ReadDeviceBlock2(BSTR device, LONG size, SHORT* data);
        LONG WriteDeviceBlock2(BSTR device, LONG size, SHORT* data);
        LONG ReadDeviceRandom(BSTR list, LONG size, LONG* data);
        LONG WriteDeviceRandom(BSTR list, LONG size, LONG* data);
        LONG ReadDeviceRandom2(BSTR list, LONG size, SHORT* data);
        LONG WriteDeviceRandom2(BSTR list, LONG size, SHORT* data);
        LONG GetDevice(BSTR device, LONG* data);
        LONG SetDevice(BSTR device, LONG data);
        LONG GetDevice2(BSTR device, SHORT* data);
        LONG SetDevice2(BSTR device, SHORT data);
        LONG ReadBuffer(LONG startIo, LONG address, LONG size, SHORT* data);
        LONG WriteBuffer(LONG startIo, LONG address, LONG size, SHORT* data);
        LONG GetClockData(SHORT* year, SHORT* month, SHORT* day, SHORT* dayOfWeek, SHORT* hour, SHORT* minute, SHORT* second);
        LONG SetClockData(SHORT year, SHORT month, SHORT day, SHORT dayOfWeek, SHORT hour, SHORT minute, SHORT second);
        LONG CheckDeviceString(BSTR device, LONG checkType, LONG size, LONG* deviceType, BSTR* deviceName, LONG* deviceNumber, LONG* deviceRadix);
        LONG EntryDeviceStatus(BSTR list, LONG size, LONG monitorCycle, LONG* data);
        LONG FreeDeviceStatus();
        LONG GetCpuListOnEther(LONG timeout, LONG listSize, LONG* list, LONG* count);

    private:
        struct Watch
        {
            Device device;
            LONG expected = 0;
            bool satisfied = false;
        };

        class Lock;

        LONG OpenLocked();
        void CloseSocketLocked();
        void StopMonitor();
        void MonitorLoop(DWORD cycleMs);
        LONG Request(WORD command, WORD subcommand, const std::vector<BYTE>& body, std::vector<BYTE>& reply);
        LONG ReadWords(const Device& device, DWORD address, LONG points, std::vector<WORD>& words);
        LONG WriteWords(const Device& device, DWORD address, const std::vector<WORD>& words);
        LONG ReadBlock(BSTR text, LONG size, std::vector<WORD>& words);
        LONG WriteBlock(BSTR text, const std::vector<WORD>& words);
        LONG ReadRandom(const std::vector<Device>& devices, std::vector<DWORD>& values);
        LONG WriteRandom(const std::vector<Device>& devices, const std::vector<DWORD>& values);
        LONG ParseList(BSTR list, LONG size, std::vector<Device>& devices);
        LONG ReadOne(const Device& device, DWORD& value);
        LONG WriteOne(const Device& device, DWORD value);
        LONG Unsupported(const wchar_t* function);

        const bool _programType;
        CRITICAL_SECTION _lock;
        SOCKET _socket = INVALID_SOCKET;
        bool _open = false;
        DWORD _timeoutMs = 10000;
        std::map<std::wstring, LONG> _longs;
        std::map<std::wstring, std::wstring> _strings;
        LONGLONG _clockOffset = 0;

        std::thread _monitor;
        HANDLE _monitorStop = nullptr;
        std::vector<Watch> _watches;
        StatusCallback _statusCallback;
    };
}
