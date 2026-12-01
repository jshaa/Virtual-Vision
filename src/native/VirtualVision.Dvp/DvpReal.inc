// Included inside Dvp.cpp's anonymous namespace. All device calls go to the kept
// vendor DLL. Only STREAM_EVENT_PROCESSED (2) has its pixels replaced.
struct RealCamera
{
    std::mutex gate;
    size_t next = 0;
    bool hasFrame = false;
    uint64_t lastId = 0;
    int32_t width = 0, height = 0, format = -1;
    int cachedIndex = -1;
    int32_t cachedWidth = 0, cachedHeight = 0, cachedFormat = -1;
    std::shared_ptr<std::vector<uint8_t>> pixels;
};

struct RealHook : std::enable_shared_from_this<RealHook>
{
    uint32_t handle;
    StreamRegistration receiver;
    std::shared_ptr<RealCamera> camera;
};

struct RealEvent
{
    uint32_t handle;
    EventRegistration receiver;
};

std::mutex RealGate;
std::recursive_mutex RealEventGate;
std::unordered_map<uint32_t, std::shared_ptr<RealCamera>> RealCameras;
std::vector<std::shared_ptr<RealHook>> RealHooks;
std::vector<RealEvent> RealEvents;

std::shared_ptr<RealCamera> RealCameraFor(uint32_t handle)
{
    std::lock_guard<std::mutex> lock(RealGate);
    auto& camera = RealCameras[handle];
    if (!camera) camera = std::make_shared<RealCamera>();
    return camera;
}

int32_t InvokeRealStream(const StreamRegistration& receiver, uint32_t handle, int32_t event, Frame* frame, void* buffer)
{
    __try { return receiver.proc(handle, event, receiver.context, frame, buffer); }
    __except (EXCEPTION_EXECUTE_HANDLER) { return 0; }
}

void InvokeRealEvent(const EventRegistration& receiver, uint32_t handle)
{
    uint8_t variant[256] = {};
    __try { receiver.proc(handle, EventFrameLost, receiver.context, 0, variant); }
    __except (EXCEPTION_EXECUTE_HANDLER) { }
}

void RealReplacementFailed(uint32_t handle, const std::string& reason)
{
    std::lock_guard<std::recursive_mutex> eventsLock(RealEventGate);
    Log("replacement failed for camera " + std::to_string(handle) + ": " + reason + "; real pixels were NOT delivered");
    std::vector<EventRegistration> events;
    {
        std::lock_guard<std::mutex> lock(RealGate);
        for (const auto& item : RealEvents)
            if (item.handle == handle && item.receiver.event == EventFrameLost) events.push_back(item.receiver);
    }
    for (const auto& receiver : events) InvokeRealEvent(receiver, handle);
}

int32_t ReplaceRealFrame(uint32_t handle, int32_t event, void* context, Frame* frame, void* buffer)
{
    (void)buffer; // Never send the real image when file substitution fails.
    auto hook = static_cast<RealHook*>(context)->shared_from_this();
    try
    {
        UINT stride = 0;
        size_t bytes = 0;
        if (frame == nullptr || frame->bits != Bits8 || !ImageLayout(frame->iWidth, frame->iHeight, frame->format, stride, bytes)
            || frame->uBytes < bytes)
        {
            RealReplacementFailed(handle, "unsupported or invalid frame layout (Mono8/BGR24/RGB24 required)");
            return 0;
        }

        std::shared_ptr<std::vector<uint8_t>> pixels;
        bool firstHandler = false;
        {
            auto& camera = *hook->camera;
            std::lock_guard<std::mutex> lock(camera.gate);
            firstHandler = !camera.hasFrame || camera.lastId != frame->uFrameID || camera.width != frame->iWidth
                || camera.height != frame->iHeight || camera.format != frame->format;
            if (firstHandler)
            {
                camera.hasFrame = true;
                camera.lastId = frame->uFrameID;
                camera.width = frame->iWidth;
                camera.height = frame->iHeight;
                camera.format = frame->format;
                if (camera.next >= Images.size() && Config.loop) camera.next = 0;
                const int index = camera.next < Images.size() ? static_cast<int>(camera.next++) : -1;
                if (index < 0)
                {
                    camera.pixels.reset();
                    camera.cachedIndex = -1;
                }
                else if (index != camera.cachedIndex || camera.cachedWidth != frame->iWidth || camera.cachedHeight != frame->iHeight
                    || camera.cachedFormat != frame->format)
                {
                    camera.pixels.reset();
                    camera.cachedIndex = -1; // A decode exception must not leave a previous frame available to another handler.
                    auto decoded = std::make_shared<std::vector<uint8_t>>();
                    UINT sourceWidth = 0, sourceHeight = 0;
                    struct Apartment
                    {
                        HRESULT result = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
                        ~Apartment() { if (SUCCEEDED(result)) CoUninitialize(); }
                    } apartment;
                    Microsoft::WRL::ComPtr<IWICImagingFactory> factory;
                    const bool loaded = (SUCCEEDED(apartment.result) || apartment.result == RPC_E_CHANGED_MODE)
                        && SUCCEEDED(CoCreateInstance(CLSID_WICImagingFactory, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(factory.GetAddressOf())))
                        && LoadImage(factory.Get(), Config.frames + L"\\" + Images[static_cast<size_t>(index)],
                            frame->iWidth, frame->iHeight, frame->format, *decoded, sourceWidth, sourceHeight);
                    camera.pixels = loaded ? decoded : nullptr;
                    camera.cachedIndex = loaded ? index : -1;
                    camera.cachedWidth = frame->iWidth;
                    camera.cachedHeight = frame->iHeight;
                    camera.cachedFormat = frame->format;
                }
                if (camera.pixels && index >= 0) Log("real frame " + std::to_string(frame->uFrameID) + " replaced with " + Utf8(Images[static_cast<size_t>(index)])
                    + " " + std::to_string(frame->iWidth) + "x" + std::to_string(frame->iHeight));
            }
            pixels = camera.pixels;
        }
        if (!pixels)
        {
            if (firstHandler) RealReplacementFailed(handle, "folder exhausted, image unreadable, or image size differs from the camera");
            return 0;
        }
        Frame delivered = *frame;
        delivered.uBytes = static_cast<uint32_t>(pixels->size());
        return InvokeRealStream(hook->receiver, handle, event, &delivered, pixels->data());
    }
    catch (const std::exception& error)
    {
        RealReplacementFailed(handle, error.what());
        return 0;
    }
}

int32_t RegisterRealStream(uint32_t handle, StreamCallback proc, int32_t event, void* context)
{
    using Register = int32_t (*)(uint32_t, StreamCallback, int32_t, void*);
    if (proc == nullptr) return StatusParameterInvalid;
    if (event != 2) return RealCall<Register>("dvpRegisterStreamCallback", handle, proc, event, context);
    auto hook = std::make_shared<RealHook>();
    hook->handle = handle;
    hook->receiver = { proc, event, context };
    hook->camera = RealCameraFor(handle);
    {
        std::lock_guard<std::mutex> lock(RealGate);
        RealHooks.push_back(hook); // Own the context before the SDK can invoke it.
    }
    const auto result = RealCall<Register>("dvpRegisterStreamCallback", handle, &ReplaceRealFrame, event, hook.get());
    if (result != StatusOk)
    {
        std::lock_guard<std::mutex> lock(RealGate);
        RealHooks.erase(std::remove(RealHooks.begin(), RealHooks.end(), hook), RealHooks.end());
    }
    return result;
}

int32_t UnregisterRealStream(uint32_t handle, StreamCallback proc, int32_t event, void* context)
{
    using Unregister = int32_t (*)(uint32_t, StreamCallback, int32_t, void*);
    std::shared_ptr<RealHook> hook;
    {
        std::lock_guard<std::mutex> lock(RealGate);
        for (const auto& item : RealHooks)
            if (item->handle == handle && item->receiver.proc == proc && item->receiver.event == event && item->receiver.context == context)
            { hook = item; break; }
    }
    const auto result = RealCall<Unregister>("dvpUnregisterStreamCallback", handle, hook ? &ReplaceRealFrame : proc,
        event, hook ? static_cast<void*>(hook.get()) : context);
    if (result == StatusOk && hook)
    {
        std::lock_guard<std::mutex> lock(RealGate);
        RealHooks.erase(std::remove(RealHooks.begin(), RealHooks.end(), hook), RealHooks.end());
    }
    return result;
}

int32_t RegisterRealEvent(uint32_t handle, EventCallback proc, int32_t event, void* context, bool remove)
{
    using Register = int32_t (*)(uint32_t, EventCallback, int32_t, void*);
    const auto result = RealCall<Register>(remove ? "dvpUnregisterEventCallback" : "dvpRegisterEventCallback", handle, proc, event, context);
    if (result == StatusOk)
    {
        std::lock_guard<std::recursive_mutex> eventsLock(RealEventGate);
        std::lock_guard<std::mutex> lock(RealGate);
        if (remove) RealEvents.erase(std::remove_if(RealEvents.begin(), RealEvents.end(), [&](const RealEvent& item) {
            return item.handle == handle && item.receiver.proc == proc && item.receiver.event == event && item.receiver.context == context;
        }), RealEvents.end());
        else RealEvents.push_back({ handle, { proc, event, context } });
    }
    return result;
}

int32_t CloseReal(uint32_t handle)
{
    const auto result = RealCall<int32_t (*)(uint32_t)>("dvpClose", handle);
    if (result == StatusOk)
    {
        std::lock_guard<std::recursive_mutex> eventsLock(RealEventGate);
        std::lock_guard<std::mutex> lock(RealGate);
        RealHooks.erase(std::remove_if(RealHooks.begin(), RealHooks.end(), [handle](const auto& item) { return item->handle == handle; }), RealHooks.end());
        RealEvents.erase(std::remove_if(RealEvents.begin(), RealEvents.end(), [handle](const auto& item) { return item.handle == handle; }), RealEvents.end());
        RealCameras.erase(handle);
    }
    return result;
}

int32_t StartReal(uint32_t handle)
{
    if (Images.empty()) { Log("real acquisition refused: the replacement folder has no images"); return StatusFailed; }
    auto camera = RealCameraFor(handle);
    {
        std::lock_guard<std::mutex> lock(camera->gate);
        camera->hasFrame = false;
    }
    return RealCall<int32_t (*)(uint32_t)>("dvpStart", handle);
}
