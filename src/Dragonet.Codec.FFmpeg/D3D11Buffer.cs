using Dragonet.Sdk;
using FFmpeg.AutoGen;
namespace Dragonet.Codec.FFmpeg;

internal sealed unsafe class D3D11Buffer : ID3D11VideoBuffer {
    private readonly object gate=new();private nint frame;
    public D3D11Buffer(AVFrame* source){frame=(nint)ffmpeg.av_frame_clone(source);if(frame==0)throw new OutOfMemoryException();}
    public MemoryKind Kind=>MemoryKind.D3D11Texture;
    public Memory<byte> CpuMemory=>throw new NotSupportedException("GPU texture has no CPU mapping.");
    public int Length=>0;
    // Deliberately no unguarded pointer access; UseTexture holds the context lock.
    public nint NativeHandle=>0;
    public void UseTexture(Action<D3D11Texture> action) {
        lock(gate) {
            if(frame==0)throw new ObjectDisposedException(nameof(D3D11Buffer));
            var f=(AVFrame*)frame;var frames=(AVHWFramesContext*)f->hw_frames_ctx->data;
            var device=(AVD3D11VADeviceContext*)frames->device_ctx->hwctx;
            ((delegate* unmanaged[Cdecl]<void*,void>)device->@lock.Pointer)(device->lock_ctx);
            try{action(new((nint)f->data[0],checked((int)(nint)f->data[1]),f->width,f->height,f->colorspace==AVColorSpace.AVCOL_SPC_BT709,f->color_range==AVColorRange.AVCOL_RANGE_JPEG));}
            finally{((delegate* unmanaged[Cdecl]<void*,void>)device->unlock.Pointer)(device->lock_ctx);}
        }
    }
    public void Dispose(){lock(gate){var f=(AVFrame*)frame;ffmpeg.av_frame_free(&f);frame=0;}}
}
