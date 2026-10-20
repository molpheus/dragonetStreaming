using System.Net;
namespace Dragonet.Sdk;

// Optional transport extension. SDP is out-of-band; it is never a private RTP payload.
public interface IRtpSessionTransport : ITransportPlugin {
    string CreateSessionDescription(IPEndPoint destination);
}
public interface IRtpClockStatus {string ClockStatus {get;}}
