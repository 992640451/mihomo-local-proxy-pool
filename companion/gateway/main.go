// One process per MuMu session. Only the local ADB forward and selected
// loopback Mixed listener are reachable from this process.
package main

import (
	"bufio"
	"context"
	"crypto/hmac"
	"crypto/rand"
	"crypto/sha256"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"os"
	"strconv"
	"time"

	"golang.org/x/net/proxy"
	"gvisor.dev/gvisor/pkg/buffer"
	"gvisor.dev/gvisor/pkg/tcpip"
	"gvisor.dev/gvisor/pkg/tcpip/header"
	"gvisor.dev/gvisor/pkg/tcpip/link/channel"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv4"
	"gvisor.dev/gvisor/pkg/tcpip/network/ipv6"
	"gvisor.dev/gvisor/pkg/tcpip/stack"
	"gvisor.dev/gvisor/pkg/tcpip/transport/tcp"
	"gvisor.dev/gvisor/pkg/tcpip/transport/udp"
)

const mtu = 1400

func main() {
	var forward, port int
	var secret string
	input, output := controlStream()
	reader := bufio.NewReader(input)
	if _, err := fmt.Fscanln(reader, &forward, &port, &secret); err != nil || port < firstPool || port >= firstPool+100 || forward < 1 || forward > 65535 || len(secret) != 64 {
		os.Exit(1)
	}
	monitorParent(reader, false)
	address := "127.0.0.1:" + strconv.Itoa(port)
	dialer, err := proxy.SOCKS5("tcp", address, nil, nil)
	if err != nil {
		os.Exit(1)
	}
	g := gateway{dialer: dialer.(proxy.ContextDialer), relay: &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: port}, slots: make(chan struct{}, 1024)}
	g.configureResolver()
	link, err := net.DialTimeout("tcp", "127.0.0.1:"+strconv.Itoa(forward), 3*time.Second)
	if err != nil {
		os.Exit(1)
	}
	defer link.Close()
	if authenticate(link, []byte(secret)) != nil {
		os.Exit(1)
	}
	nic := channel.New(512, mtu, "")
	s := stack.New(stack.Options{
		NetworkProtocols:   []stack.NetworkProtocolFactory{ipv4.NewProtocol, ipv6.NewProtocol},
		TransportProtocols: []stack.TransportProtocolFactory{tcp.NewProtocol, udp.NewProtocol},
	})
	if s.CreateNIC(1, nic) != nil || s.SetPromiscuousMode(1, true) != nil || s.SetSpoofing(1, true) != nil {
		os.Exit(1)
	}
	s.SetRouteTable([]tcpip.Route{{Destination: header.IPv4EmptySubnet, NIC: 1}, {Destination: header.IPv6EmptySubnet, NIC: 1}})
	s.SetTransportProtocolHandler(tcp.ProtocolNumber, tcp.NewForwarder(s, 0, 256, g.tcp).HandlePacket)
	s.SetTransportProtocolHandler(udp.ProtocolNumber, udp.NewForwarder(s, g.udp).HandlePacket)
	fmt.Fprintln(output, "ready")
	monitorParent(reader, true)
	go sendPackets(nic, link)
	receivePackets(nic, link)
}

// Mutual proof over two nonces. A local client cannot read the TUN or
// substitute a socket by observing the public name in adb forward --list.
func authenticate(link net.Conn, key []byte) error {
	link.SetDeadline(time.Now().Add(4 * time.Second))
	nonce := make([]byte, 64)
	if _, err := rand.Read(nonce[:32]); err != nil {
		return err
	}
	if _, err := link.Write(nonce[:32]); err != nil {
		return err
	}
	if _, err := io.ReadFull(link, nonce[32:]); err != nil {
		return err
	}
	proof := func(role byte) []byte {
		m := hmac.New(sha256.New, key)
		m.Write([]byte{role})
		m.Write(nonce)
		return m.Sum(nil)
	}
	peer := make([]byte, 32)
	if _, err := io.ReadFull(link, peer); err != nil || !hmac.Equal(peer, proof(1)) {
		return errors.New("invalid VPN peer")
	}
	if _, err := link.Write(proof(2)); err != nil {
		return err
	}
	if _, err := io.ReadFull(link, peer[:1]); err != nil || peer[0] != 1 {
		return errors.New("handshake incomplete")
	}
	return link.SetDeadline(time.Time{})
}

// Each frame carries exactly one IP packet. A zero length is a heartbeat.
func sendPackets(nic *channel.Endpoint, link net.Conn) {
	defer link.Close()
	frame := make([]byte, mtu+2)
	for {
		ctx, cancel := context.WithTimeout(context.Background(), 3*time.Second)
		p := nic.ReadContext(ctx)
		cancel()
		n := 0
		if p != nil {
			if p.Size() > mtu {
				p.DecRef()
				continue
			}
			for _, part := range p.AsSlices() {
				n += copy(frame[2+n:], part)
			}
			p.DecRef()
		}
		binary.BigEndian.PutUint16(frame, uint16(n))
		link.SetWriteDeadline(time.Now().Add(12 * time.Second))
		if _, err := link.Write(frame[:n+2]); err != nil {
			return
		}
	}
}

func receivePackets(nic *channel.Endpoint, link net.Conn) {
	in := bufio.NewReaderSize(link, 32768)
	var size [2]byte
	for {
		link.SetReadDeadline(time.Now().Add(15 * time.Second))
		if _, err := io.ReadFull(in, size[:]); err != nil {
			return
		}
		n := binary.BigEndian.Uint16(size[:])
		if n == 0 {
			continue
		}
		if n > mtu {
			return
		}
		data := make([]byte, n)
		if _, err := io.ReadFull(in, data); err != nil {
			return
		}
		var proto tcpip.NetworkProtocolNumber
		switch data[0] >> 4 {
		case 4:
			proto = ipv4.ProtocolNumber
		case 6:
			proto = ipv6.ProtocolNumber
		default:
			continue
		}
		p := stack.NewPacketBuffer(stack.PacketBufferOptions{Payload: buffer.MakeWithData(data)})
		nic.InjectInbound(proto, p)
		p.DecRef()
	}
}
