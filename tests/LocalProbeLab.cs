using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

// A SOCKS origin that owns both endpoints. It never dials the requested
// destination, and the per-run TLS certificate never enters the Windows store.
public sealed class LocalProbeLab : IDisposable
{
    readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);
    readonly RSA key;
    readonly X509Certificate2 certificate;
    volatile bool disposed;
    public volatile string Response="HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n";
    public volatile string Method,Error;
    public int Hits;
    public int Port {get{return ((IPEndPoint)listener.LocalEndpoint).Port;}}
    public LocalProbeLab()
    {
        key=new RSACng(2048);
        var request=new CertificateRequest("CN=localhost",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        // Schannel on .NET Framework needs a key container for the listening end.
        // Import a disposable per-run key. Do not persist it or add any trust.
        using (var created=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(1))) {
            var password=Guid.NewGuid().ToString("N");
            byte[] pkcs=created.Export(X509ContentType.Pfx,password);
            try { certificate=new X509Certificate2(pkcs,password,X509KeyStorageFlags.UserKeySet); }
            finally { Array.Clear(pkcs,0,pkcs.Length); }
        }
        listener.Start();
        new Thread(Serve){IsBackground=true}.Start();
    }
    void Serve()
    {
        while (!disposed) try {
            var client=listener.AcceptTcpClient();
            ThreadPool.QueueUserWorkItem(delegate{ ServeOne(client); });
        } catch { if(!disposed) Error="accept"; }
    }
    void ServeOne(TcpClient client)
    {
        using(client) try {
            client.ReceiveTimeout=4500;
            var input=client.GetStream();
            if(input.ReadByte()!=5) throw new IOException("not SOCKS");
            int count=input.ReadByte();
            while(count-->0) input.ReadByte();
            input.Write(new byte[]{5,0},0,2);
            if(input.ReadByte()!=5 || input.ReadByte()!=1 || input.ReadByte()!=0 || input.ReadByte()!=1 ||
                input.ReadByte()!=127 || input.ReadByte()!=0 || input.ReadByte()!=0 || input.ReadByte()!=1 ||
                input.ReadByte()*256+input.ReadByte()!=19998) throw new IOException("unexpected test destination");
            input.Write(new byte[]{5,0,0,1,127,0,0,1,0,0},0,10);
            using (var tls=new SslStream(input,false)) {
                tls.AuthenticateAsServer(certificate,false,SslProtocols.Tls12,false);
                var header=new StringBuilder();
                while (header.Length<2048) {
                    int c=tls.ReadByte();
                    if (c<0) throw new IOException("request ended");
                    header.Append((char)c);
                    if (c==10 && header.ToString().EndsWith("\r\n\r\n")) break;
                }
                string text=header.ToString();
                if (!text.Contains(" /generate_204 HTTP/1.1\r\nHost: 127.0.0.1\r\n") ||
                    text.Contains("Authorization:") || text.Contains("Cookie:")) throw new IOException("unexpected HTTP headers");
                Method=text.Split(' ')[0]; Interlocked.Increment(ref Hits);
                byte[] reply=Encoding.ASCII.GetBytes(Response);
                if (reply.Length==0) { Thread.Sleep(1500); return; }
                tls.Write(reply,0,9);
                Thread.Sleep(14);
                tls.Write(reply,9,reply.Length-9);
            }
        } catch(Exception ex) { if (!disposed) Error=ex.Message; }
    }
    public Func<Stream,string,Task<Stream>> LocalTls()
    {
        return delegate(Stream wire,string host) {
            if (host!="127.0.0.1") throw new InvalidOperationException();
            var tls=new SslStream(wire,false,delegate(object sender,X509Certificate cert,X509Chain chain,SslPolicyErrors errors){
                return cert!=null && cert.GetCertHashString()==certificate.GetCertHashString();
            });
            tls.AuthenticateAsClient("localhost",null,SslProtocols.Tls12,false);
            return Task.FromResult<Stream>(tls);
        };
    }
    public void Dispose()
    {
        disposed=true; listener.Stop(); certificate.Dispose(); key.Dispose();
    }
}
