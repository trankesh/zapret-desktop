using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace ZapretDesktop
{
    internal enum VpnPingMethod { ProxyGet, ProxyHead, Tcp, Icmp }

    // Only the private authenticated worker is dialled. Hostname resolution for
    // the HTTPS request belongs to that outbound, not to the system HTTP proxy.
    internal static class VpnHttpProbe
    {
        const int Deadline=6500;
        internal static Task<int> Measure(int port,string user,string secret,Uri target,bool head,CancellationToken cancel)
        {
            if (target!=VpnCore.ProbeUrl(false) && target!=VpnCore.ProbeUrl(true))
                throw new InvalidOperationException("Неизвестный адрес проверки VPN.");
            return ViaWorker(port,user,secret,target,head,cancel,Authenticate);
        }
        static async Task<Stream> Authenticate(Stream stream,string host)
        {
            var tls=new SslStream(stream,false);
            try {
                await tls.AuthenticateAsClientAsync(host).ConfigureAwait(false);
                return tls;
            } catch { tls.Dispose(); throw; }
        }

        // Test fixtures supply their own loopback transport. Production always
        // uses SslStream with the platform's certificate and hostname checks.
        static async Task<int> ViaWorker(int port,string user,string secret,Uri target,bool head,CancellationToken cancel,
            Func<Stream,string,Task<Stream>> secure)
        {
            cancel.ThrowIfCancellationRequested();
            using (var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using (var client=new TcpClient(AddressFamily.InterNetwork){NoDelay=true})
            using (limit.Token.Register(()=>client.Close())) {
                limit.CancelAfter(Deadline);
                try {
                    var token=limit.Token;
                    await client.ConnectAsync(IPAddress.Loopback,port).ConfigureAwait(false);
                    var stream=client.GetStream();
                    await Login(stream,user,secret,token).ConfigureAwait(false);
                    // Do not charge process creation, local admission or queue time
                    // to the server. Include its connection, TLS and final headers.
                    var timer=Stopwatch.StartNew();
                    await Connect(stream,target,token).ConfigureAwait(false);
                    using (var tls=await secure(stream,target.IdnHost).ConfigureAwait(false)) {
                        await Request(tls,target,head,token).ConfigureAwait(false);
                        timer.Stop();
                        token.ThrowIfCancellationRequested();
                        if (timer.ElapsedMilliseconds>Deadline) throw new IOException();
                        return Math.Max(1,(int)Math.Ceiling(timer.Elapsed.TotalMilliseconds));
                    }
                } catch (Exception) {
                    cancel.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("Сервер не вернул ожидаемый ответ по HTTPS. Проверь подписку или выбери другой сайт проверки.");
                }
            }
        }

        static Task Send(Stream stream,byte[] buffer,CancellationToken token)
        {
            return stream.WriteAsync(buffer,0,buffer.Length,token);
        }
        static async Task<byte[]> Read(Stream stream,int length,CancellationToken token)
        {
            byte[] data=new byte[length];
            int i=0;
            while (i<length) {
                int n=await stream.ReadAsync(data,i,length-i,token).ConfigureAwait(false);
                if (n<=0) throw new EndOfStreamException();
                i+=n;
            }
            return data;
        }
        static async Task Login(Stream stream,string user,string password,CancellationToken token)
        {
            await Send(stream,new byte[]{5,1,2},token).ConfigureAwait(false);
            byte[] hello=await Read(stream,2,token).ConfigureAwait(false);
            if (hello[0]!=5 || hello[1]!=2 || user.Length<1 || user.Length>255 || password.Length<1 || password.Length>255)
                throw new IOException();
            byte[] auth=new byte[3+user.Length+password.Length];
            auth[0]=1; auth[1]=(byte)user.Length;
            Encoding.ASCII.GetBytes(user,0,user.Length,auth,2);
            auth[2+user.Length]=(byte)password.Length;
            Encoding.ASCII.GetBytes(password,0,password.Length,auth,3+user.Length);
            try { await Send(stream,auth,token).ConfigureAwait(false); }
            finally { Array.Clear(auth,0,auth.Length); }
            byte[] result=await Read(stream,2,token).ConfigureAwait(false);
            if (result[0]!=1 || result[1]!=0) throw new IOException();
        }
        static async Task Connect(Stream stream,Uri target,CancellationToken token)
        {
            byte[] host=Encoding.ASCII.GetBytes(target.IdnHost);
            if (host.Length==0 || host.Length>255) throw new IOException();
            byte[] request=new byte[7+host.Length];
            request[0]=5; request[1]=1; request[3]=3; request[4]=(byte)host.Length;
            Buffer.BlockCopy(host,0,request,5,host.Length);
            request[5+host.Length]=(byte)(target.Port>>8); request[6+host.Length]=(byte)target.Port;
            await Send(stream,request,token).ConfigureAwait(false);
            var reply=await Read(stream,4,token).ConfigureAwait(false);
            if (reply[0]!=5 || reply[1]!=0 || reply[2]!=0) throw new IOException();
            int length=reply[3]==1 ? 4 : reply[3]==4 ? 16 : reply[3]==3 ? (await Read(stream,1,token).ConfigureAwait(false))[0] : 0;
            if (length==0) throw new IOException();
            await Read(stream,length+2,token).ConfigureAwait(false);
        }
        static async Task Request(Stream stream,Uri target,bool head,CancellationToken token)
        {
            string line=(head ? "HEAD " : "GET ")+target.PathAndQuery+" HTTP/1.1\r\nHost: "+target.IdnHost+
                "\r\nAccept: */*\r\nCache-Control: no-cache\r\nConnection: close\r\n\r\n";
            await Send(stream,Encoding.ASCII.GetBytes(line),token).ConfigureAwait(false);
            // Both fixed probe URLs return 204. A captive portal, redirect, error
            // page or partial status line must never be scored as a fast server.
            var buffer=new byte[16384];
            int used=0;
            while (used<buffer.Length) {
                int n=await stream.ReadAsync(buffer,used,buffer.Length-used,token).ConfigureAwait(false);
                if (n==0) throw new EndOfStreamException();
                int start=Math.Max(0,used-3);
                used+=n;
                for (int i=start;i<=used-4;i++) {
                    if (buffer[i]!=13 || buffer[i+1]!=10 || buffer[i+2]!=13 || buffer[i+3]!=10) continue;
                    string header=Encoding.ASCII.GetString(buffer,0,i);
                    string status=header.Split('\r')[0];
                    if (i+4!=used || !(status.StartsWith("HTTP/1.1 204 ",StringComparison.Ordinal) ||
                        status.StartsWith("HTTP/1.0 204 ",StringComparison.Ordinal) || status=="HTTP/1.1 204" || status=="HTTP/1.0 204"))
                        throw new IOException();
                    return;
                }
            }
            throw new InvalidDataException();
        }
    }
}
