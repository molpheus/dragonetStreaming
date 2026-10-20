#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <new>
using Microsoft::WRL::ComPtr;
// WinUI 3 interface, as defined by microsoft.ui.xaml.media.dxinterop.h.
struct __declspec(uuid("63aad0b8-7c24-40ff-85a8-640d944cc325")) PanelNative : IUnknown {
    virtual HRESULT STDMETHODCALLTYPE SetSwapChain(IDXGISwapChain*)=0;
};
struct Presenter {
    ComPtr<PanelNative> panel;ComPtr<ID3D11Device> device;ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGISwapChain1> chain;ComPtr<ID3D11VideoDevice> video;ComPtr<ID3D11VideoContext> videoContext;
    ComPtr<ID3D11VideoProcessorEnumerator> enumeration;ComPtr<ID3D11VideoProcessor> processor;
    UINT width=0,height=0;
    void Reset(){panel->SetSwapChain(nullptr);processor.Reset();enumeration.Reset();videoContext.Reset();video.Reset();chain.Reset();context.Reset();device.Reset();width=height=0;}
    HRESULT Setup(ID3D11Device* source,UINT w,UINT h) {
        Reset();device=source;width=w;height=h;device->GetImmediateContext(&context);
        HRESULT hr=device.As(&video);if(FAILED(hr))return hr;hr=context.As(&videoContext);if(FAILED(hr))return hr;
        ComPtr<IDXGIDevice> dxgi;ComPtr<IDXGIAdapter> adapter;ComPtr<IDXGIFactory2> factory;
        if(FAILED(hr=device.As(&dxgi)) || FAILED(hr=dxgi->GetAdapter(&adapter)) || FAILED(hr=adapter->GetParent(IID_PPV_ARGS(&factory))))return hr;
        DXGI_SWAP_CHAIN_DESC1 desc={};desc.Width=w;desc.Height=h;desc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.SampleDesc.Count=1;desc.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;desc.BufferCount=2;
        desc.SwapEffect=DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;desc.AlphaMode=DXGI_ALPHA_MODE_IGNORE;desc.Scaling=DXGI_SCALING_STRETCH;
        if(FAILED(hr=factory->CreateSwapChainForComposition(device.Get(),&desc,nullptr,&chain)))return hr;
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC content={};content.InputFrameFormat=D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        content.InputWidth=content.OutputWidth=w;content.InputHeight=content.OutputHeight=h;content.Usage=D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;
        if(FAILED(hr=video->CreateVideoProcessorEnumerator(&content,&enumeration)) || FAILED(hr=video->CreateVideoProcessor(enumeration.Get(),0,&processor)))return hr;
        return panel->SetSwapChain(chain.Get());
    }
    HRESULT Draw(ID3D11Texture2D* texture,UINT slice,UINT w,UINT h,UINT flags) {
        ComPtr<ID3D11Device> source;texture->GetDevice(&source);HRESULT hr;
        if(source.Get()!=device.Get() || width!=w || height!=h || !chain){if(FAILED(hr=Setup(source.Get(),w,h)))return hr;}
        if(FAILED(hr=device->GetDeviceRemovedReason()))return hr;
        D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC in={};in.ViewDimension=D3D11_VPIV_DIMENSION_TEXTURE2D;in.Texture2D.ArraySlice=slice;
        ComPtr<ID3D11VideoProcessorInputView> input;
        if(FAILED(hr=video->CreateVideoProcessorInputView(texture,enumeration.Get(),&in,&input)))return hr;
        ComPtr<ID3D11Texture2D> target;if(FAILED(hr=chain->GetBuffer(0,IID_PPV_ARGS(&target))))return hr;
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC out={};out.ViewDimension=D3D11_VPOV_DIMENSION_TEXTURE2D;
        ComPtr<ID3D11VideoProcessorOutputView> output;
        if(FAILED(hr=video->CreateVideoProcessorOutputView(target.Get(),enumeration.Get(),&out,&output)))return hr;
        RECT rect={0,0,(LONG)w,(LONG)h};videoContext->VideoProcessorSetStreamSourceRect(processor.Get(),0,TRUE,&rect);
        videoContext->VideoProcessorSetStreamDestRect(processor.Get(),0,TRUE,&rect);
        videoContext->VideoProcessorSetOutputTargetRect(processor.Get(),TRUE,&rect);
        videoContext->VideoProcessorSetStreamAutoProcessingMode(processor.Get(),0,FALSE);
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE color={};color.YCbCr_Matrix=flags&1; color.Nominal_Range=(flags&2)?2:1;videoContext->VideoProcessorSetStreamColorSpace(processor.Get(),0,&color);
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE rgb={};rgb.RGB_Range=0;videoContext->VideoProcessorSetOutputColorSpace(processor.Get(),&rgb);
        D3D11_VIDEO_PROCESSOR_STREAM stream={};stream.Enable=TRUE;stream.pInputSurface=input.Get();
        if(FAILED(hr=videoContext->VideoProcessorBlt(processor.Get(),output.Get(),0,1,&stream)))return hr;
        return chain->Present(0,0);
    }
};
extern "C" __declspec(dllexport) HRESULT PresenterCreate(IUnknown* panel,void** result) {
    if(!panel || !result)return E_INVALIDARG;*result=nullptr;auto p=new(std::nothrow) Presenter;if(!p)return E_OUTOFMEMORY;
    HRESULT hr=panel->QueryInterface(IID_PPV_ARGS(&p->panel));if(FAILED(hr)){delete p;return hr;}*result=p;return S_OK;
}
extern "C" __declspec(dllexport) HRESULT PresenterDraw(void* handle,void* texture,UINT slice,UINT w,UINT h,UINT flags) {
    if(!handle || !texture || w<16 || h<16 || w>3840 || h>2160)return E_INVALIDARG;
    auto p=(Presenter*)handle;HRESULT hr=p->Draw((ID3D11Texture2D*)texture,slice,w,h,flags);if(FAILED(hr))p->Reset();return hr;
}
extern "C" __declspec(dllexport) void PresenterDestroy(void* handle){if(handle){auto p=(Presenter*)handle;p->Reset();delete p;}}
