using Dragonet.Sdk;
using Xunit;
namespace Dragonet.Tests;
public class EncoderTuningTests {
    [Theory]
    [InlineData(0,0,0)][InlineData(8_000_000,800_000,1)][InlineData(800_000_000,800_000_000,600)]
    public void AcceptValidBounds(int max,int buffer,int gop) => new EncoderTuning("veryfast",max,buffer,gop).Validate(8_000_000);
    [Theory]
    [InlineData(7_000_000,800_000,30)][InlineData(8_000_000,-1,30)][InlineData(8_000_000,800_000_001,30)]
    public void RejectInvalidLimits(int max,int buffer,int gop) => Assert.ThrowsAny<ArgumentException>(()=>new EncoderTuning("ultrafast",max,buffer,gop).Validate(8_000_000));
}
