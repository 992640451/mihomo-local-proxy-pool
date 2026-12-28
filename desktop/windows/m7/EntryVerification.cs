using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        [DllImport("iphlpapi.dll")]
        static extern uint GetBestInterface(uint destination,out uint index);

        static bool ValidEntryIp(string ip)
        {
            IPAddress address;
            return IPAddress.TryParse(ip,out address) && address.AddressFamily==AddressFamily.InterNetwork &&
                address.ToString()==ip && PublicAddress(address);
        }

        static NetworkInterface DirectInterface(string ip)
        {
            uint index;
            Require(ValidEntryIp(ip),"候选入口地址无效。");
            int official=SingleProcess("ziyoumaoCore");
            if(official>0)
                Require(EntryTable.Read(official,SingleProcess("ziyoumao"),new int[0])!="connected",
                    "自由猫客户端仍在监听。请断开连接，等待系统路由恢复后重试。");
            Require(GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(ip).GetAddressBytes(),0),out index)==0,
                "无法确认入口路由，请检查本机网络。");
            var adapter=NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n=>
                n.OperationalStatus==OperationalStatus.Up && n.Supports(NetworkInterfaceComponent.IPv4) &&
                n.GetIPProperties().GetIPv4Properties().Index==index);
            Require(adapter!=null && (adapter.NetworkInterfaceType==NetworkInterfaceType.Ethernet ||
                adapter.NetworkInterfaceType==NetworkInterfaceType.Wireless80211 ||
                adapter.NetworkInterfaceType==NetworkInterfaceType.GigabitEthernet) &&
                adapter.GetPhysicalAddress().GetAddressBytes().Length>0 &&
                !adapter.Description.ToLowerInvariant().Contains("wintun") &&
                !adapter.Name.Equals("ziyoumao",StringComparison.OrdinalIgnoreCase),
                "入口经过隧道或非直连网卡"+(adapter==null?"":"（"+adapter.Name+"）")+"，请恢复原直连网络。");
            return adapter;
        }

        static string EntryNetwork(NetworkInterface adapter)
        {
            var gateways=adapter.GetIPProperties().GatewayAddresses.Select(g=>g.Address)
                .Where(a=>a.AddressFamily==AddressFamily.InterNetwork).Select(a=>a.ToString()).OrderBy(a=>a);
            return SecretBox.Hex(adapter.Id+"|"+adapter.GetPhysicalAddress()+"|"+String.Join(",",gateways));
        }

        // Never send authentication material during certificate discovery.
        sealed class CertificateIdentity
        {
            internal readonly string pin,spki;

            internal CertificateIdentity(byte[] der)
            {
                // Include algorithm and parameters (e.g. the EC curve), not just key bits.
                var certificate=Org.BouncyCastle.Asn1.X509.X509CertificateStructure.GetInstance(der);
                using(var hash=SHA256.Create())
                {
                    pin=Digest(hash,der);
                    spki=Digest(hash,certificate.SubjectPublicKeyInfo.GetDerEncoded());
                }
            }

            static string Digest(SHA256 hash,byte[] data)
            {
                return BitConverter.ToString(hash.ComputeHash(data)).Replace("-","").ToLowerInvariant();
            }
        }

        static CertificateIdentity InspectCertificate(JObject node,string ip,bool alwaysFingerprint)
        {
            CertificateIdentity fingerprint=null;
            string stage="TCP 连接";
            using(var socket=new TcpClient(AddressFamily.InterNetwork))
            using(var timer=new Timer(_=>socket.Close(),null,6500,Timeout.Infinite))
            {
                try
                {
                    socket.Connect(IPAddress.Parse(ip),(int)node["port"]);
                    stage="TLS 握手";
                    using(var stream=new SslStream(socket.GetStream(),false,(sender,cert,chain,errors)=>{
                        if(!alwaysFingerprint && errors==SslPolicyErrors.None)return true;
                        if(cert!=null)fingerprint=new CertificateIdentity(cert.GetRawCertData());
                        return false;
                    }))
                        stream.AuthenticateAsClient((string)node["sni"]);
                    return null;
                }
                catch(Exception e)
                {
                    if(fingerprint!=null)return fingerprint;
                    if(e is SocketException && ((SocketException)e).SocketErrorCode==SocketError.ConnectionRefused)
                        throw new UserError("入口拒绝 TCP 连接，请确认入口地址和端口。");
                    throw new UserError(stage+"未完成，可能超时或被对端断开。请核对入口后重试。");
                }
            }
        }

        static void SetEntry(JObject proxy,JObject route)
        {
            proxy["server"]=(string)route["ip"];
            proxy["skip-cert-verify"]=false;
            if(!String.IsNullOrEmpty((string)route["pin"]))proxy["fingerprint"]=(string)route["pin"];
        }

        // Retry only transport failures. A completed response with the wrong
        // region, a rejected certificate or a changed listener must stop the check.
        static JObject CheckedExitResponse(Func<JObject> query,string protocol,string expected)
        {
            JObject data;
            for(int attempt=0;;attempt++)
            {
                try {data=query();break;}
                catch(UserError error){throw new UserError(protocol+" 出口验证失败。"+error.Message);}
                catch(Exception error)
                {
                    if(attempt==0 && (error is IOException || error is SocketException || error is ObjectDisposedException))
                    {
                        Thread.Sleep(250);
                        continue;
                    }
                    throw new UserError(protocol+" 未能通过节点完成到 ipwho.is 的 HTTPS 请求，请检查入口证书和节点连通性。");
                }
            }
            var country=(string)data["country_code"];
            Require(country!=null && country.Length==2 && country.All(c=>c>='A' && c<='Z'),
                protocol+" 出口查询未返回有效地区。");
            Require(expected=="ZZ" || expected=="EU" || expected==country,
                protocol+" 出口地区为 "+country+"，与预期的 "+expected+" 不符，已停止应用。");
            return data;
        }

        static JObject CheckExit(int pid,int port,bool socks,string expected)
        {
            return CheckedExitResponse(()=>{
                Require(EntryTable.Owns(pid,port),"本地监听端口已变化，已停止检查。");
                return QueryExit(port,socks);
            },socks?"SOCKS5":"HTTP",expected);
        }

        static string VerifyPair(int pid,int port,string protocol,string region)
        {
            var first=CheckExit(pid,port,protocol=="SOCKS5",region);
            var second=CheckExit(pid,port,protocol!="HTTP",region);
            Require((string)first["country_code"]==(string)second["country_code"],"两次出口地区不一致，请重新验证。");
            return (string)first["country_code"];
        }

        string VerifyIsolated(EntryDraft draft,JObject source,Pool pool)
        {
            if(draft.smartRegion!=null)CheckSmartEntry(draft,source);
            var adapter=DirectInterface(draft.ip);
            Require(EntryNetwork(adapter)==draft.network,"验证网络已改变，请重新检查。");
            var proxy=(JObject)source.DeepClone();
            proxy["name"]="ppm-check";
            SetEntry(proxy,draft.Route());
            return WithEntryCore(proxy,(pid,port)=>VerifyPair(pid,port,draft.smartRegion!=null?"Mixed":pool.protocol,
                draft.smartRegion??RegionFromName((string)source["name"])),adapter.Name);
        }
    }
}
