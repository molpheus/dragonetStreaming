using System.Net;
namespace Dragonet.Transport.Rtp;
internal static class PtpClockPool {
    private sealed class Entry {public required PtpClockClient Clock;public required Task Ready;public int Users;}
    private static readonly Dictionary<string,Entry> entries=[];
    public sealed class Lease(string key,PtpClockClient clock) : IAsyncDisposable {
        private bool disposed;public PtpClockClient Clock=>clock;
        public async ValueTask DisposeAsync() {
            PtpClockClient? release=null;lock(entries){if(disposed)return;disposed=true;if(entries.TryGetValue(key,out var e) && --e.Users==0){entries.Remove(key);release=e.Clock;}}
            if(release!=null)await release.DisposeAsync();
        }
    }
    public static async Task<Lease> Acquire(string local,string master,int domain,CancellationToken token) {
        if(!IPAddress.TryParse(local,out var nic) || nic.Equals(IPAddress.Any) || !IPAddress.TryParse(master,out var leader))throw new ArgumentException("PTP requires an explicit local interface IPv4 and leader IPv4 address.");
        string key=$"{nic}/{leader}/{domain}";Entry e;
        lock(entries) {if(!entries.TryGetValue(key,out e!)){var clock=new PtpClockClient(nic,leader,domain);e=new(){Clock=clock,Ready=clock.StartAsync()};entries[key]=e;}e.Users++;}
        var lease=new Lease(key,e.Clock);try{await e.Ready.WaitAsync(token);return lease;}catch{await lease.DisposeAsync();throw;}
    }
}
