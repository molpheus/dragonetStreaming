using System.Net;
using System.Net.Sockets;
namespace Dragonet.Transport.Rtp;
internal static class RtpNetwork {
    public static bool Multicast(IPAddress address)=>address.AddressFamily==AddressFamily.InterNetwork && address.GetAddressBytes()[0] is >=224 and <=239;
    public static IPAddress Interface(string address) {
        if(address.Length==0)return IPAddress.Any;
        if(!IPAddress.TryParse(address,out var ip) || ip.AddressFamily!=AddressFamily.InterNetwork || Multicast(ip))throw new ArgumentException("Network interface must be a local IPv4 address.");return ip;
    }
    public static Socket Sender(string local) {
        var ip=Interface(local);var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){SendBufferSize=4*1024*1024};
        try{socket.Bind(new IPEndPoint(ip,0));socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastTimeToLive,1);socket.MulticastLoopback=true;if(!ip.Equals(IPAddress.Any))socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.MulticastInterface,ip.GetAddressBytes());return socket;}
        catch{socket.Dispose();throw;}
    }
    public static Socket Receiver(IPEndPoint bind,string group,string local,int receiveBuffer=4*1024*1024) {
        var socket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp){ReceiveBufferSize=receiveBuffer};
        try {
            var ip=Interface(local);
            if(group.Length>0) {
                if(!IPAddress.TryParse(group,out var address) || !Multicast(address))throw new ArgumentException("Receive group must be IPv4 multicast.");
                socket.SetSocketOption(SocketOptionLevel.Socket,SocketOptionName.ReuseAddress,true);socket.Bind(new IPEndPoint(IPAddress.Any,bind.Port));
                socket.SetSocketOption(SocketOptionLevel.IP,SocketOptionName.AddMembership,new MulticastOption(address,ip));
            }else socket.Bind(new IPEndPoint(ip.Equals(IPAddress.Any)?bind.Address:ip,bind.Port));
            return socket;
        }catch{socket.Dispose();throw;}
    }
}
