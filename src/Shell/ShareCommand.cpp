// x64 Explorer command. No CLR, plugin loading, device discovery or elevation in Explorer.
#define UNICODE
#define _UNICODE
#include <windows.h>
#include <shobjidl.h>
#include <shlwapi.h>
#include <new>
#include <string>

static const GUID CommandId = {0xd74d6056,0xa0aa,0x43f5,{0xb7,0x46,0x19,0x8f,0x65,0x3b,0xb5,0x21}};
static LONG objects;

// Single framed UTF-16 list. Never split a multi-select into independent sends.
static HRESULT transfer(IShellItemArray* items) {
    DWORD count = 0;
    if (!items || FAILED(items->GetCount(&count)) || !count) return E_INVALIDARG;
    if (count > 4096) return HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW);
    std::wstring data(2, L'\0');
    for (DWORD i=0; i<count; ++i) {
        IShellItem* item = nullptr;
        HRESULT hr = items->GetItemAt(i, &item);
        if (FAILED(hr)) return hr;
        PWSTR path = nullptr;
        SFGAOF flags = 0;
        hr = item->GetAttributes(SFGAO_FOLDER, &flags);
        if (SUCCEEDED(hr) && !(flags & SFGAO_FOLDER)) hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
        item->Release();
        if (!path || FAILED(hr)) { CoTaskMemFree(path); return E_INVALIDARG; }
        data.append(path);
        CoTaskMemFree(path);
        data.push_back(0);
        if (data.size() > 524288) return HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW);
    }
    DWORD size = static_cast<DWORD>(data.size()*2 - 4);
    memcpy(data.data(), &size, 4);
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    std::wstring name = L"\\\\.\\pipe\\DeskMonitor.Share." + std::to_wstring(session);
    HANDLE pipe = CreateFileW(name.c_str(), GENERIC_WRITE, 0, nullptr, OPEN_EXISTING,
        FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION, nullptr);
    if (pipe == INVALID_HANDLE_VALUE) return HRESULT_FROM_WIN32(GetLastError());
    OVERLAPPED io{};
    io.hEvent = CreateEventW(nullptr, TRUE, FALSE, nullptr);
    DWORD sent = 0;
    if (io.hEvent && !WriteFile(pipe, data.data(), size+4, &sent, &io) && GetLastError()==ERROR_IO_PENDING) {
        if (WaitForSingleObject(io.hEvent, 750)!=WAIT_OBJECT_0) CancelIoEx(pipe,&io);
        GetOverlappedResult(pipe,&io,&sent,TRUE);
    }
    if (io.hEvent) CloseHandle(io.hEvent);
    CloseHandle(pipe);
    return sent==size+4 ? S_OK : E_FAIL;
}

template<class T> class Object : public T {
    LONG refs = 1;
public:
    Object() { InterlockedIncrement(&objects); }
    virtual ~Object() { InterlockedDecrement(&objects); }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG n=InterlockedDecrement(&refs);
        if (!n) delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out=nullptr;
        if (id!=IID_IUnknown && id!=__uuidof(T)) return E_NOINTERFACE;
        *out=static_cast<T*>(this);
        AddRef();
        return S_OK;
    }
};

class Command final : public Object<IExplorerCommand> {
public:
    HRESULT STDMETHODCALLTYPE GetTitle(IShellItemArray*, PWSTR* out) override {
        return SHStrDupW(L"通过 DeskMonitor 分享…", out);
    }
    HRESULT STDMETHODCALLTYPE GetIcon(IShellItemArray*, PWSTR* out) override { *out=nullptr; return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetToolTip(IShellItemArray*, PWSTR* out) override { *out=nullptr; return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetCanonicalName(GUID* id) override { *id=CommandId; return S_OK; }
    HRESULT STDMETHODCALLTYPE GetState(IShellItemArray* items, BOOL, EXPCMDSTATE* state) override {
        DWORD count=0;
        *state=items && SUCCEEDED(items->GetCount(&count)) && count ? ECS_ENABLED : ECS_HIDDEN;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE Invoke(IShellItemArray* items, IBindCtx*) override {
        HRESULT hr;
        try { hr=transfer(items); } catch (...) { hr=E_OUTOFMEMORY; }
        if (FAILED(hr)) MessageBoxW(nullptr,hr==HRESULT_FROM_WIN32(ERROR_BUFFER_OVERFLOW)
            ? L"选择过多，请分批分享。" : L"请启动 DeskMonitor 并启用文件分享，仅支持普通文件。",L"DeskMonitor",MB_OK|MB_ICONINFORMATION);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetFlags(EXPCMDFLAGS* flags) override { *flags=ECF_DEFAULT; return S_OK; }
    HRESULT STDMETHODCALLTYPE EnumSubCommands(IEnumExplorerCommand** out) override { *out=nullptr; return E_NOTIMPL; }
};

class Factory final : public Object<IClassFactory> {
public:
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** out) override {
        if (outer) return CLASS_E_NOAGGREGATION;
        auto obj = new(std::nothrow) Command;
        if (!obj) return E_OUTOFMEMORY;
        HRESULT hr=obj->QueryInterface(iid,out);
        obj->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL locked) override {
        if (locked) InterlockedIncrement(&objects); else InterlockedDecrement(&objects);
        return S_OK;
    }
};

extern "C" __declspec(dllexport) HRESULT __stdcall DllGetClassObject(REFCLSID id, REFIID iid, void** out) {
    if (id!=CommandId) return CLASS_E_CLASSNOTAVAILABLE;
    auto factory = new(std::nothrow) Factory;
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr=factory->QueryInterface(iid,out);
    factory->Release();
    return hr;
}
extern "C" __declspec(dllexport) HRESULT __stdcall DllCanUnloadNow() { return objects==0 ? S_OK : S_FALSE; }
