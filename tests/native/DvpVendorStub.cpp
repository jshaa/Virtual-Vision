// Test double for the vendor DLL: physical frames are green, have vendor ids and
// timestamps, and are emitted ONLY by dvpTriggerFire after dvpStart.
#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <cstring>
#include <vector>

struct Frame
{
    int32_t format, bits;
    uint32_t bytes;
    int32_t width, height;
    uint64_t id, timestamp;
    double exposure;
    float gain;
    int32_t position;
    bool flipH, flipV, rotate, opposite;
    uint32_t flags, value;
    uint64_t trigger, user, extra;
    uint32_t reserved[22];
};
static_assert(sizeof(Frame) == 184 && offsetof(Frame, id) == 24, "vendor frame ABI");
struct Buffer { int32_t mode; uint32_t size; bool drop, lite; uint32_t reserved[32]; };
struct IntDescr { int32_t step, min, max, fallback; uint32_t reserved[32]; };
struct Count { uint32_t received, dropped, ignored, error, ok, out, resent, processed; float fps, procFps; uint32_t reserved[32]; };
using Callback = int32_t (*)(uint32_t, int32_t, void*, Frame*, void*);
using Event = int32_t (*)(uint32_t, int32_t, void*, int32_t, void*);
struct Registration { Callback proc; int32_t event; void* context; };
static std::vector<Registration> Callbacks;
static Buffer Buffers{ 1, 4, true, true, {} };
static Count Counts{};
static bool Open = false, Started = false;
static uint32_t Starts = 0;
static int32_t Width = 3, Height = 2, Format = 10, Bits = 0;
static uint32_t Bytes = 18;

#define API extern "C" __declspec(dllexport) int32_t
API dvpRefresh(uint32_t* count) { if (!count) return -4; *count = 1; return 1; }
API dvpEnum(uint32_t index, void* info)
{
    if (!info) return -4;
    if (index) return -1100;
    memset(info, 0, 1216);
    memcpy(static_cast<char*>(info) + 128, "REAL_DSR8KC", 11);
    memcpy(static_cast<char*>(info) + 640, "REAL_CAMERA", 11);
    memcpy(static_cast<char*>(info) + 768, "VENDOR_SERIAL", 13);
    return 1;
}
API dvpOpenByName(const char* name, int32_t, uint32_t* handle)
{
    if (!name || !handle) return -4;
    if (strcmp(name, "REAL_CAMERA")) return -1100;
    if (Open) return -1102;
    *handle = 77; Open = true; return 1;
}
API dvpClose(uint32_t handle) { if (!Open || handle != 77) return -13; Started = Open = false; Callbacks.clear(); return 1; }
API dvpIsOnline(uint32_t handle, bool* value) { if (!value) return -4; if (!Open || handle != 77) return -13; *value = true; return 1; }
API dvpStart(uint32_t handle) { if (!Open || handle != 77) return -13; Started = true; ++Starts; Counts = {}; return 1; }
API dvpStop(uint32_t handle) { if (!Open || handle != 77) return -13; Started = false; return 1; }
API dvpGetStreamState(uint32_t handle, int32_t* state) { if (!state) return -4; if (!Open || handle != 77) return -13; *state = Started ? 2 : 0; return 1; }
API dvpGetBufferConfig(uint32_t handle, Buffer* value) { if (!value) return -4; if (!Open || handle != 77) return -13; *value = Buffers; return 1; }
API dvpSetBufferConfig(uint32_t handle, Buffer value) { if (!Open || handle != 77) return -13; Buffers = value; return 1; }
API dvpGetBufferQueueSizeDescr(uint32_t handle, IntDescr* value) { if (!value) return -4; if (!Open || handle != 77) return -13; *value = { 1, 1, 32, 4, {} }; return 1; }
API dvpGetFrameCount(uint32_t handle, Count* value) { if (!value) return -4; if (!Open || handle != 77) return -13; *value = Counts; return 1; }
API dvpRegisterStreamCallback(uint32_t handle, Callback proc, int32_t event, void* context)
{
    if (!Open || handle != 77) return -13;
    if (!proc) return -4;
    Callbacks.push_back({ proc, event, context }); return 1;
}
API dvpUnregisterStreamCallback(uint32_t handle, Callback proc, int32_t event, void* context)
{
    if (!Open || handle != 77) return -13;
    Callbacks.erase(std::remove_if(Callbacks.begin(), Callbacks.end(), [&](const Registration& r) {
        return r.proc == proc && r.event == event && r.context == context;
    }), Callbacks.end()); return 1;
}
API dvpRegisterEventCallback(uint32_t handle, Event, int32_t, void*) { return Open && handle == 77 ? 1 : -13; }
API dvpUnregisterEventCallback(uint32_t handle, Event, int32_t, void*) { return Open && handle == 77 ? 1 : -13; }
API dvpTriggerFire(uint32_t handle)
{
    if (!Open || handle != 77) return -13;
    if (!Started) return -10;
    Frame frame{};
    frame.format = Format; frame.bits = Bits; frame.bytes = Bytes; frame.width = Width; frame.height = Height;
    frame.id = 1000u + ++Counts.received; frame.timestamp = 123456789; frame.exposure = 2500;
    frame.gain = 2; frame.trigger = 9000u + Counts.received;
    uint8_t pixels[18] = {};
    for (int i = 0; i < 18; i += 3) pixels[i + 1] = 200;
    ++Counts.ok;
    for (const auto& receiver : Callbacks) receiver.proc(handle, receiver.event, receiver.context, &frame, pixels);
    ++Counts.out; ++Counts.processed;
    return 1;
}
API StubStartCount() { return static_cast<int32_t>(Starts); }
API StubFrameLayout(int32_t width, int32_t height, uint32_t bytes, int32_t format, int32_t bits)
{ Width = width; Height = height; Bytes = bytes; Format = format; Bits = bits; return 1; }
