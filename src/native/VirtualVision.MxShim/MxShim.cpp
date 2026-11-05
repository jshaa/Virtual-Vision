// COM classes that stand in for MX Component's ActUtlType, ActProgType, ActUtlType64 and ActProgType64.
//
// The interfaces and event IDs are the product's own, so programs compiled against MX Component use these classes without
// a rebuild. `vv mx install` points the product's class IDs here with a TreatAs key; removing that key restores the product.
#include "MxCore.h"

#include <atlbase.h>
#include <atlcom.h>
#include <atlctl.h>

#include <memory>

#include "MxShim_h.h"
#include "MxForwarders.inc"

EXTERN_C IMAGE_DOS_HEADER __ImageBase;

namespace
{
    constexpr UINT DeliverStatusMessage = WM_APP + 1;

    // The product's class IDs. A registration-free manifest asks for these directly, without a TreatAs step.
    constexpr GUID ProductActUtlType = { 0x63885648, 0x1785, 0x41A4, { 0x82, 0xD5, 0xC5, 0x78, 0xD2, 0x9E, 0x4D, 0xA8 } };
    constexpr GUID ProductActProgType = { 0x78703D55, 0x4042, 0x4046, { 0x84, 0x5D, 0x7B, 0xBE, 0x83, 0xFB, 0x2F, 0x44 } };
    constexpr GUID ProductActUtlType64 = { 0xF0B1A112, 0xBFCB, 0x4DA3, { 0x95, 0x35, 0xC2, 0x96, 0xD6, 0x9A, 0x17, 0xE0 } };
    constexpr GUID ProductActProgType64 = { 0xA6EBE2CA, 0x37B5, 0x47C8, { 0x93, 0x7B, 0xD0, 0x44, 0x25, 0xAF, 0xF7, 0xDC } };

    HMODULE ThisModule()
    {
        return reinterpret_cast<HMODULE>(&__ImageBase);
    }

    /// <summary>The type library embedded in this DLL. It is never registered, so it cannot collide with the product's.</summary>
    HRESULT LoadOwnTypeLib(ITypeLib** library)
    {
        wchar_t path[MAX_PATH] = {};
        GetModuleFileNameW(ThisModule(), path, MAX_PATH);
        return LoadTypeLibEx(path, REGKIND_NONE, library);
    }

    HRESULT LoadTypeInfo(REFGUID guid, ITypeInfo** info)
    {
        CComPtr<ITypeLib> library;
        const HRESULT result = LoadOwnTypeLib(&library);
        return FAILED(result) ? result : library->GetTypeInfoOfGuid(guid, info);
    }

    /// <summary>IDispatch from the embedded type library, including the by-reference arrays the MX functions take.</summary>
    template <class Interface, const IID* InterfaceId>
    class EmbeddedDispatch : public Interface
    {
    public:
        STDMETHODIMP GetTypeInfoCount(UINT* count) override
        {
            if (count == nullptr)
            {
                return E_POINTER;
            }

            *count = 1;
            return S_OK;
        }

        STDMETHODIMP GetTypeInfo(UINT index, LCID, ITypeInfo** info) override
        {
            if (index != 0)
            {
                return DISP_E_BADINDEX;
            }

            return LoadTypeInfo(*InterfaceId, info);
        }

        STDMETHODIMP GetIDsOfNames(REFIID, LPOLESTR* names, UINT count, LCID, DISPID* ids) override
        {
            CComPtr<ITypeInfo> info;
            const HRESULT result = VtableInfo(&info);
            return FAILED(result) ? result : info->GetIDsOfNames(names, count, ids);
        }

        STDMETHODIMP Invoke(DISPID id, REFIID riid, LCID, WORD flags, DISPPARAMS* parameters, VARIANT* value, EXCEPINFO* exception, UINT* argument) override
        {
            if (riid != IID_NULL)
            {
                return DISP_E_UNKNOWNINTERFACE;
            }

            CComPtr<ITypeInfo> info;
            const HRESULT result = VtableInfo(&info);
            return FAILED(result) ? result : info->Invoke(static_cast<Interface*>(this), id, flags, parameters, value, exception, argument);
        }

    private:
        // ITypeInfo::Invoke calls through the vtable, so a dual interface needs its TKIND_INTERFACE side.
        static HRESULT VtableInfo(ITypeInfo** info)
        {
            CComPtr<ITypeInfo> dispatch;
            HRESULT result = LoadTypeInfo(*InterfaceId, &dispatch);
            if (FAILED(result))
            {
                return result;
            }

            HREFTYPE reference = 0;
            result = dispatch->GetRefTypeOfImplType(static_cast<UINT>(-1), &reference);
            return FAILED(result) ? result : dispatch->GetRefTypeInfo(reference, info);
        }
    };

    /// <summary>Delivers OnDeviceStatus on the thread that created the control, as an STA caller expects.</summary>
    class StatusDelivery
    {
    public:
        struct Message
        {
            std::wstring device;
            LONG value;
            LONG returnCode;
        };

        using Target = std::function<void(const std::wstring&, LONG, LONG)>;

        explicit StatusDelivery(Target target)
            : _target(std::move(target))
        {
            APTTYPE type = APTTYPE_MTA;
            APTTYPEQUALIFIER qualifier = APTTYPEQUALIFIER_NONE;
            const bool singleThreaded = SUCCEEDED(CoGetApartmentType(&type, &qualifier)) && (type == APTTYPE_STA || type == APTTYPE_MAINSTA);
            if (singleThreaded)
            {
                WNDCLASSW windowClass = {};
                windowClass.lpfnWndProc = &StatusDelivery::WindowProc;
                windowClass.hInstance = ThisModule();
                windowClass.lpszClassName = L"VirtualVisionMxShimDelivery";
                RegisterClassW(&windowClass);
                _window = CreateWindowExW(0, windowClass.lpszClassName, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, windowClass.hInstance, this);
            }
        }

        ~StatusDelivery()
        {
            if (_window != nullptr)
            {
                DestroyWindow(_window);
            }
        }

        StatusDelivery(const StatusDelivery&) = delete;
        StatusDelivery& operator=(const StatusDelivery&) = delete;

        void Post(const std::wstring& device, LONG value, LONG returnCode)
        {
            if (_window != nullptr)
            {
                auto* message = new Message{ device, value, returnCode };
                if (!PostMessageW(_window, DeliverStatusMessage, 0, reinterpret_cast<LPARAM>(message)))
                {
                    delete message;
                }

                return;
            }

            // A multithreaded caller has no message loop to wait for.
            const HRESULT initialized = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
            _target(device, value, returnCode);
            if (SUCCEEDED(initialized))
            {
                CoUninitialize();
            }
        }

    private:
        static LRESULT CALLBACK WindowProc(HWND window, UINT id, WPARAM wide, LPARAM longValue)
        {
            if (id == WM_NCCREATE)
            {
                const auto* create = reinterpret_cast<const CREATESTRUCTW*>(longValue);
                SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(create->lpCreateParams));
            }
            else if (id == DeliverStatusMessage)
            {
                std::unique_ptr<Message> message(reinterpret_cast<Message*>(longValue));
                auto* self = reinterpret_cast<StatusDelivery*>(GetWindowLongPtrW(window, GWLP_USERDATA));
                if (self != nullptr)
                {
                    self->_target(message->device, message->value, message->returnCode);
                }

                return 0;
            }

            return DefWindowProcW(window, id, wide, longValue);
        }

        Target _target;
        HWND _window = nullptr;
    };

    /// <summary>The ActiveX side of ActUtlType and ActProgType: programs may paste them on a form instead of creating them in code.</summary>
    template <class T, class Interface, const IID* InterfaceId, const CLSID* ClassId, const IID* EventsId>
    class ATL_NO_VTABLE ControlClass :
        public CComObjectRootEx<CComMultiThreadModel>,
        public CComCoClass<T, ClassId>,
        public EmbeddedDispatch<Interface, InterfaceId>,
        public IConnectionPointContainerImpl<T>,
        public IConnectionPointImpl<T, EventsId, CComDynamicUnkArray>,
        public CComControl<T>,
        public IOleControlImpl<T>,
        public IOleObjectImpl<T>,
        public IOleInPlaceActiveObjectImpl<T>,
        public IOleInPlaceObjectWindowlessImpl<T>,
        public IViewObjectExImpl<T>,
        public IPersistStreamInitImpl<T>,
        public IPersistStorageImpl<T>,
        public IQuickActivateImpl<T>,
        public IProvideClassInfo2
    {
    public:
        ControlClass(bool programType)
            : m_core(std::make_unique<mx::Core>(programType))
        {
            // Hosts such as WinForms AxHost in-place activate windowed controls only.
            this->m_bWindowOnly = TRUE;
            this->m_bAutoSize = FALSE;
        }

        DECLARE_NO_REGISTRY()
        DECLARE_PROTECT_FINAL_CONSTRUCT()
        DECLARE_OLEMISC_STATUS(OLEMISC_INVISIBLEATRUNTIME | OLEMISC_RECOMPOSEONRESIZE | OLEMISC_CANTLINKINSIDE | OLEMISC_INSIDEOUT | OLEMISC_ACTIVATEWHENVISIBLE | OLEMISC_SETCLIENTSITEFIRST)

        BEGIN_COM_MAP(T)
            COM_INTERFACE_ENTRY_IID(*InterfaceId, Interface)
            COM_INTERFACE_ENTRY2(IDispatch, Interface)
            COM_INTERFACE_ENTRY(IConnectionPointContainer)
            COM_INTERFACE_ENTRY(IOleControl)
            COM_INTERFACE_ENTRY(IOleObject)
            COM_INTERFACE_ENTRY(IOleInPlaceActiveObject)
            COM_INTERFACE_ENTRY(IOleInPlaceObjectWindowless)
            COM_INTERFACE_ENTRY(IOleInPlaceObject)
            COM_INTERFACE_ENTRY2(IOleWindow, IOleInPlaceObjectWindowless)
            COM_INTERFACE_ENTRY(IViewObjectEx)
            COM_INTERFACE_ENTRY(IViewObject2)
            COM_INTERFACE_ENTRY(IViewObject)
            COM_INTERFACE_ENTRY(IPersistStreamInit)
            COM_INTERFACE_ENTRY2(IPersist, IPersistStreamInit)
            COM_INTERFACE_ENTRY_IID(IID_IPersistStream, IPersistStreamInit)
            COM_INTERFACE_ENTRY(IPersistStorage)
            COM_INTERFACE_ENTRY(IQuickActivate)
            COM_INTERFACE_ENTRY(IProvideClassInfo)
            COM_INTERFACE_ENTRY(IProvideClassInfo2)
        END_COM_MAP()

        BEGIN_PROP_MAP(T)
        END_PROP_MAP()

        BEGIN_MSG_MAP(T)
            CHAIN_MSG_MAP(CComControl<T>)
            DEFAULT_REFLECTION_HANDLER()
        END_MSG_MAP()

        HRESULT FinalConstruct()
        {
            auto delivery = std::make_shared<StatusDelivery>([this](const std::wstring& device, LONG value, LONG code) { FireOnDeviceStatus(device, value, code); });
            m_delivery = delivery;
            m_core->SetStatusCallback([delivery](const std::wstring& device, LONG value, LONG code) { delivery->Post(device, value, code); });
            return S_OK;
        }

        void FinalRelease()
        {
            m_core.reset();
            m_delivery.reset();
        }

        // A form saved with the real control carries that control's private property format. Nothing in it can move a
        // program's connection: the route comes from mxshim.ini and from what the program sets at run time.
        HRESULT IPersistStreamInit_Load(LPSTREAM, const ATL_PROPMAP_ENTRY*)
        {
            this->m_bRequiresSave = FALSE;
            return S_OK;
        }

        STDMETHODIMP GetClassInfo(ITypeInfo** info) override
        {
            return LoadTypeInfo(*ClassId, info);
        }

        STDMETHODIMP GetGUID(DWORD kind, GUID* guid) override
        {
            if (guid == nullptr)
            {
                return E_POINTER;
            }

            if (kind != GUIDKIND_DEFAULT_SOURCE_DISP_IID)
            {
                return E_INVALIDARG;
            }

            *guid = *EventsId;
            return S_OK;
        }

        STDMETHODIMP GetViewStatus(DWORD* status) override
        {
            *status = VIEWSTATUS_SOLIDBKGND | VIEWSTATUS_OPAQUE;
            return S_OK;
        }

    protected:
        std::unique_ptr<mx::Core> m_core;

    private:
        void FireOnDeviceStatus(const std::wstring& device, LONG value, LONG code)
        {
            using Point = IConnectionPointImpl<T, EventsId, CComDynamicUnkArray>;
            CComBSTR name(device.c_str());
            this->Lock();
            const int count = Point::m_vec.GetSize();
            std::vector<CComPtr<IUnknown>> sinks;
            for (int i = 0; i < count; ++i)
            {
                sinks.emplace_back(Point::m_vec.GetAt(i));
            }

            this->Unlock();
            for (const auto& sink : sinks)
            {
                CComQIPtr<IDispatch> dispatch(sink);
                if (dispatch != nullptr)
                {
                    CComVariant arguments[3];
                    arguments[2] = name;
                    arguments[1] = value;
                    arguments[0] = code;
                    DISPPARAMS parameters = { arguments, nullptr, 3, 0 };
                    dispatch->Invoke(1, IID_NULL, LOCALE_USER_DEFAULT, DISPATCH_METHOD, &parameters, nullptr, nullptr, nullptr);
                }
            }
        }

        std::shared_ptr<StatusDelivery> m_delivery;
    };

    class ActUtlTypeControl : public ControlClass<ActUtlTypeControl, IActUtlType, &IID_IActUtlType, &CLSID_VVActUtlType, &DIID__IActUtlTypeEvents>
    {
    public:
        ActUtlTypeControl()
            : ControlClass(false)
        {
        }

        BEGIN_CONNECTION_POINT_MAP(ActUtlTypeControl)
            CONNECTION_POINT_ENTRY(DIID__IActUtlTypeEvents)
        END_CONNECTION_POINT_MAP()

        MX_FORWARD_IACTUTLTYPE
    };

    class ActProgTypeControl : public ControlClass<ActProgTypeControl, IActProgType, &IID_IActProgType, &CLSID_VVActProgType, &DIID__IActProgTypeEvents>
    {
    public:
        ActProgTypeControl()
            : ControlClass(true)
        {
        }

        BEGIN_CONNECTION_POINT_MAP(ActProgTypeControl)
            CONNECTION_POINT_ENTRY(DIID__IActProgTypeEvents)
        END_CONNECTION_POINT_MAP()

        MX_FORWARD_IACTPROGTYPE
    };

    /// <summary>The 64-bit wrappers are plain objects: the product has no form control for 64-bit programs.</summary>
    class ATL_NO_VTABLE ActUtlType64Object :
        public CComObjectRootEx<CComMultiThreadModel>,
        public CComCoClass<ActUtlType64Object, &CLSID_VVActUtlType64>,
        public IActUtlType64
    {
    public:
        ActUtlType64Object()
            : m_core(std::make_unique<mx::Core>(false))
        {
        }

        DECLARE_NO_REGISTRY()

        BEGIN_COM_MAP(ActUtlType64Object)
            COM_INTERFACE_ENTRY(IActUtlType64)
        END_COM_MAP()

        MX_FORWARD_IACTUTLTYPE64

    private:
        std::unique_ptr<mx::Core> m_core;
    };

    class ATL_NO_VTABLE ActProgType64Object :
        public CComObjectRootEx<CComMultiThreadModel>,
        public CComCoClass<ActProgType64Object, &CLSID_VVActProgType64>,
        public IActProgType64
    {
    public:
        ActProgType64Object()
            : m_core(std::make_unique<mx::Core>(true))
        {
        }

        DECLARE_NO_REGISTRY()

        BEGIN_COM_MAP(ActProgType64Object)
            COM_INTERFACE_ENTRY(IActProgType64)
        END_COM_MAP()

        MX_FORWARD_IACTPROGTYPE64

    private:
        std::unique_ptr<mx::Core> m_core;
    };

    class ShimModule : public CAtlDllModuleT<ShimModule>
    {
    };

    ShimModule Module;
}

OBJECT_ENTRY_AUTO(CLSID_VVActUtlType, ActUtlTypeControl)
OBJECT_ENTRY_AUTO(CLSID_VVActProgType, ActProgTypeControl)
OBJECT_ENTRY_AUTO(CLSID_VVActUtlType64, ActUtlType64Object)
OBJECT_ENTRY_AUTO(CLSID_VVActProgType64, ActProgType64Object)

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID reserved)
{
    return Module.DllMain(reason, reserved);
}

STDAPI DllCanUnloadNow()
{
    return Module.DllCanUnloadNow();
}

STDAPI DllGetClassObject(REFCLSID requested, REFIID riid, LPVOID* result)
{
    const CLSID* id = &requested;
    if (requested == ProductActUtlType)
    {
        id = &CLSID_VVActUtlType;
    }
    else if (requested == ProductActProgType)
    {
        id = &CLSID_VVActProgType;
    }
    else if (requested == ProductActUtlType64)
    {
        id = &CLSID_VVActUtlType64;
    }
    else if (requested == ProductActProgType64)
    {
        id = &CLSID_VVActProgType64;
    }

    return Module.DllGetClassObject(*id, riid, result);
}
