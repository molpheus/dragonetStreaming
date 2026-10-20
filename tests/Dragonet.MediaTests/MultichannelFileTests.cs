using Dragonet.Codec.FFmpeg;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.MediaTests;
public class MultichannelFileTests {
    [Fact] public async Task AudioOnlyEightChannelWavePreservesAll24BitsWithoutVideoTrack() {
        string path=Path.Combine(Path.GetTempPath(),"dragonet-audio-"+Guid.NewGuid().ToString("N")+".wav");
        var format=new AudioPcmFormat(8,24);var data=new byte[format.PacketBytes];
        for(int i=0;i<240;i++)for(int c=0;c<8;c++)format.Write(data.AsSpan(i*24+c*3),(i%2==0?1:-1)*(0x120001+c*17+i));
        try {
            using(var writer=new BinaryWriter(File.Create(path))){
                writer.Write("RIFF"u8);writer.Write(60+data.Length);writer.Write("WAVEfmt "u8);writer.Write(40);writer.Write((ushort)0xFFFE);writer.Write((ushort)8);writer.Write(48000);writer.Write(48000*24);writer.Write((ushort)24);writer.Write((ushort)24);writer.Write((ushort)22);writer.Write((ushort)24);writer.Write(0x63Fu);writer.Write(new Guid("00000001-0000-0010-8000-00aa00389b71").ToByteArray());writer.Write("data"u8);writer.Write(data.Length);writer.Write(data);
            }
            await using var input=new MediaFileInput();await input.InitializeAsync(new(new(16,16,30,CodecId.H264),new Dictionary<string,string>{["sourcePath"]=path,["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??"",["audioOnly"]="true",["audioEnabled"]="true",["audioChannels"]="8",["audioBits"]="24"}));await input.StartAsync();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));int packets=0;
            await foreach(var packet in input.ReadAudioAsync(timeout.Token)){Assert.Equal(format,packet.Format);Assert.Equal(data,packet.Data);packets++;}
            Assert.Equal(1,packets);
        }finally{File.Delete(path);}
    }
    [Fact] public async Task FileResamplingReturnsInterleavedStereo24WithLowBitsIntact() {
        await using var input=new MediaFileInput();
        await input.InitializeAsync(new(new(320,180,30,CodecId.H264),new Dictionary<string,string>{["sourcePath"]=Path.Combine(AppContext.BaseDirectory,"Fixtures","av-bframes-44100.mp4"),["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??"",["audioEnabled"]="true",["audioChannels"]="2",["audioBits"]="24"}));
        await input.StartAsync();using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));int count=0;bool lowBits=false;
        await foreach(var packet in input.ReadAudioAsync(timeout.Token)) {
            Assert.Equal(new AudioPcmFormat(2,24),packet.Format);Assert.Equal(1440,packet.Data.Length);
            for(int i=0;i<packet.Data.Length;i+=3)lowBits|=packet.Data[i]!=0;
            if(++count==10)break;
        }
        Assert.Equal(10,count);Assert.True(lowBits);
    }
}
