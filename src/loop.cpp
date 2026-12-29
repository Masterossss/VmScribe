#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mmdeviceapi.h>
#include <audioclient.h>
#include <wrl/client.h>
#include <new>
#include <cstring>
using Microsoft::WRL::ComPtr;

// ABI of AUDIOCLIENT_ACTIVATION_PARAMS, process loopback, include target process tree.
struct Activation { DWORD activationType, pid, mode; };
static_assert(sizeof(Activation)==12);

struct Handler final : IActivateAudioInterfaceCompletionHandler {
    LONG refs=1;
    HANDLE done=CreateEventW(nullptr,TRUE,FALSE,nullptr);
    HRESULT result=E_FAIL;
    ComPtr<IAudioClient> client;
    ~Handler(){if(done) CloseHandle(done);}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override{
        if(!out) return E_POINTER;
        *out=nullptr;
        if(id!=__uuidof(IUnknown) && id!=__uuidof(IAgileObject) &&
           id!=__uuidof(IActivateAudioInterfaceCompletionHandler)) return E_NOINTERFACE;
        *out=static_cast<IActivateAudioInterfaceCompletionHandler*>(this);
        AddRef(); return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override {return InterlockedIncrement(&refs);}
    ULONG STDMETHODCALLTYPE Release() override {
        ULONG n=InterlockedDecrement(&refs); if(!n) delete this; return n;
    }
    HRESULT STDMETHODCALLTYPE ActivateCompleted(IActivateAudioInterfaceAsyncOperation* op) override {
        HRESULT status=E_FAIL;
        ComPtr<IUnknown> obj;
        result=op->GetActivateResult(&status,&obj);
        if(SUCCEEDED(result)) result=status;
        if(SUCCEEDED(result)) result=obj ? obj.As(&client) : E_POINTER;
        SetEvent(done); return S_OK;
    }
};

struct Source {
    ComPtr<IAudioClient> client;
    ComPtr<IAudioCaptureClient> reader;
    HANDLE tick=CreateEventW(nullptr,FALSE,FALSE,nullptr);
    ~Source() {
        if(client) client->Stop();
        reader.Reset(); client.Reset();
        if(tick) CloseHandle(tick);
    }
    HRESULT open(DWORD pid){
        if(!pid || !tick) return E_INVALIDARG;
        Activation a{1,pid,0};
        PROPVARIANT v{};
        v.vt=VT_BLOB; v.blob.cbSize=sizeof a; v.blob.pBlobData=(BYTE*)&a;
        ComPtr<Handler> cb; cb.Attach(new(std::nothrow) Handler);
        if(!cb || !cb->done) return E_OUTOFMEMORY;
        ComPtr<IActivateAudioInterfaceAsyncOperation> op;
        HRESULT hr=ActivateAudioInterfaceAsync(L"VAD\\Process_Loopback", __uuidof(IAudioClient), &v, cb.Get(), &op);
        if(FAILED(hr)) return hr;
        if(WaitForSingleObject(cb->done,8000)!=WAIT_OBJECT_0) return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
        if(FAILED(cb->result)) return cb->result;
        client=cb->client;
        WAVEFORMATEX pcm{WAVE_FORMAT_PCM,1,16000,32000,2,16,0};
        hr=client->Initialize(AUDCLNT_SHAREMODE_SHARED,AUDCLNT_STREAMFLAGS_LOOPBACK |
            AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 2000000,0,&pcm,nullptr);
        if(FAILED(hr)) return hr;
        hr=client->GetService(__uuidof(IAudioCaptureClient),(void**)reader.GetAddressOf());
        if(FAILED(hr)) return hr;
        hr=client->SetEventHandle(tick);
        return FAILED(hr)? hr : client->Start();
    }
};
#define API extern "C" __declspec(dllexport)
API HRESULT OpenSource(DWORD pid, Source** out) {
    if(!out) return E_POINTER;
    *out=nullptr;
    HRESULT hr=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    if(FAILED(hr)) return hr;
    auto s=new(std::nothrow) Source;
    hr=s ? s->open(pid) : E_OUTOFMEMORY;
    if(FAILED(hr)){delete s; CoUninitialize();} else *out=s;
    return hr;
}
API HRESULT ReadSource(Source* s, short* data, UINT32 capacity, UINT32* n) {
    *n=0;
    DWORD wait=WaitForSingleObject(s->tick,60);
    if(wait==WAIT_FAILED) return HRESULT_FROM_WIN32(GetLastError());
    while(true) {
        UINT32 frames=0;
        HRESULT hr=s->reader->GetNextPacketSize(&frames);
        if(FAILED(hr) || !frames) return hr;
        if(frames>capacity-*n) return *n ? S_OK : E_BOUNDS;
        BYTE* p=nullptr; DWORD flags=0;
        hr=s->reader->GetBuffer(&p,&frames,&flags,nullptr,nullptr);
        if(FAILED(hr) || hr==AUDCLNT_S_BUFFER_EMPTY) return FAILED(hr)?hr:S_OK;
        if(frames>capacity-*n){s->reader->ReleaseBuffer(frames); return E_BOUNDS;}
        if(!p || (flags&AUDCLNT_BUFFERFLAGS_SILENT)) memset(data+*n,0,frames*2);
        else memcpy(data+*n,p,frames*2);
        *n+=frames;
        hr=s->reader->ReleaseBuffer(frames);
        if(FAILED(hr)) return hr;
    }
}
API void CloseSource(Source* s){delete s; CoUninitialize();}

