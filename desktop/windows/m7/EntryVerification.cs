using System;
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
                "入口仍通过隧道或非直连网卡。请先断开官方客户端和其他 VPN，再重新验证。");
            return adapter;
        }

        static string EntryNetwork(NetworkInterface adapter)
        {
            var gateways=adapter.GetIPProperties().GatewayAddresses.Select(g=>g.Address)
                .Where(a=>a.AddressFamily==AddressFamily.InterNetwork).Select(a=>a.ToString()).OrderBy(a=>a);
            return SecretBox.Hex(adapter.Id+"|"+adapter.GetPhysicalAddress()+"|"+String.Join(",",gateways));
        }

        // Never send authentication material during certificate discovery.
        // A rejected certificate is recorded only for explicit, scoped fingerprint approval.
        static string InspectTls(JObject node,string ip)
        {
            string fingerprint=null;
            string stage="TCP 连接";
            using(var socket=new TcpClient(AddressFamily.InterNetwork))
            using(var timer=new Timer(_=>socket.Close(),null,6500,Timeout.Infinite))
            {
                try
                {
                    socket.Connect(IPAddress.Parse(ip),(int)node["port"]);
                    stage="TLS 握手";
                    using(var stream=new SslStream(socket.GetStream(),false,(sender,cert,chain,errors)=>{
                        if(errors==SslPolicyErrors.None)return true;
                        if(cert!=null)
                            using(var hash=SHA256.Create())
                                fingerprint=BitConverter.ToString(hash.ComputeHash(cert.GetRawCertData())).Replace("-","").ToLowerInvariant();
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

        static JObject CheckExit(int pid,int port,bool socks,string expected)
        {
            Require(EntryTable.Owns(pid,port),"本地监听端口已变化，已停止检查。");
            JObject data;
            try {data=QueryExit(port,socks);}
            catch(UserError){throw;}
            catch {throw new UserError((socks?"SOCKS5":"HTTP")+" 出口验证未完成，请检查节点、证书及出口查询服务。");}
            var country=(string)data["country_code"];
            Require(!String.IsNullOrEmpty(country) && (expected=="ZZ" || expected=="EU" || expected==country),
                "出口地区与预期不符，已停止应用。");
            return data;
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
            var adapter=DirectInterface(draft.ip);
            Require(EntryNetwork(adapter)==draft.network,"验证网络已改变，请重新检查。");
            var proxy=(JObject)source.DeepClone();
            proxy["name"]="ppm-check";
            SetEntry(proxy,draft.Route());
            return WithEntryCore(proxy,(pid,port)=>VerifyPair(pid,port,pool.protocol,
                RegionFromName((string)source["name"])),adapter.Name);
        }
    }
}
