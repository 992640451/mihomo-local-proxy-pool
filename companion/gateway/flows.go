package main

import (
	"bytes"
	"context"
	"encoding/binary"
	"io"
	"net"
	"net/netip"
	"time"

	"golang.org/x/net/proxy"
	"gvisor.dev/gvisor/pkg/tcpip/adapters/gonet"
	"gvisor.dev/gvisor/pkg/tcpip/stack"
	"gvisor.dev/gvisor/pkg/tcpip/transport/tcp"
	"gvisor.dev/gvisor/pkg/tcpip/transport/udp"
	"gvisor.dev/gvisor/pkg/waiter"
)

type gateway struct {
	dialer      proxy.ContextDialer
	relay       *net.UDPAddr
	slots       chan struct{}
	dnsFallback func([]byte) []byte
}

var virtualDNS = netip.MustParseAddrPort("198.18.0.2:53")
var virtualDNS6 = netip.MustParseAddrPort("[fdad:7070:6d00::2]:53")

func destination(id stack.TransportEndpointID) netip.AddrPort {
	ip, _ := netip.AddrFromSlice(id.LocalAddress.AsSlice())
	return netip.AddrPortFrom(ip.Unmap(), id.LocalPort)
}

func (g *gateway) connect(dst netip.AddrPort) (net.Conn, error) {
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second)
	defer cancel()
	if dst == virtualDNS || dst == virtualDNS6 {
		dst = netip.MustParseAddrPort("1.1.1.1:53")
	}
	return g.dialer.DialContext(ctx, "tcp", dst.String())
}

func (g *gateway) tcp(r *tcp.ForwarderRequest) {
	select {
	case g.slots <- struct{}{}:
		defer func() { <-g.slots }()
	default:
		r.Complete(true)
		return
	}
	upstream, err := g.connect(destination(r.ID()))
	if err != nil {
		r.Complete(true)
		return
	}
	defer upstream.Close()
	var q waiter.Queue
	ep, e := r.CreateEndpoint(&q)
	r.Complete(e != nil)
	if e != nil {
		return
	}
	device := gonet.NewTCPConn(&q, ep)
	defer device.Close()
	done := make(chan struct{}, 2)
	pump := func(to, from net.Conn) {
		io.Copy(to, from)
		if w, ok := to.(interface{ CloseWrite() error }); ok {
			w.CloseWrite()
		}
		done <- struct{}{}
	}
	go pump(device, upstream)
	go pump(upstream, device)
	<-done
	select {
	case <-done:
	case <-time.After(30 * time.Second):
	}
}

func (g *gateway) udp(r *udp.ForwarderRequest) {
	var q waiter.Queue
	ep, err := r.CreateEndpoint(&q)
	if err != nil {
		return
	}
	select {
	case g.slots <- struct{}{}:
	default:
		ep.Close()
		return
	}
	go func() {
		defer func() { <-g.slots }()
		device := gonet.NewUDPConn(&q, ep)
		defer device.Close()
		dst := destination(r.ID())
		if dst == virtualDNS || dst == virtualDNS6 {
			g.dns(device)
			return
		}
		g.datagrams(device, dst)
	}()
}

// Mihomo's Mixed listener accepts SOCKS5 UDP datagrams directly on its
// published UDP port. One connected loopback socket per flow preserves NAT.
func datagramHeader(dst netip.AddrPort) []byte {
	kind := byte(1)
	if dst.Addr().Is6() {
		kind = 4
	}
	b := append([]byte{0, 0, 0, kind}, dst.Addr().AsSlice()...)
	return binary.BigEndian.AppendUint16(b, dst.Port())
}

func (g *gateway) datagrams(device net.Conn, dst netip.AddrPort) {
	upstream, err := net.DialUDP("udp4", nil, g.relay)
	if err != nil {
		return
	}
	defer upstream.Close()
	prefix := datagramHeader(dst)
	refresh := func() {
		limit := time.Now().Add(90 * time.Second)
		device.SetReadDeadline(limit)
		upstream.SetReadDeadline(limit)
	}
	refresh()
	go func() {
		defer upstream.Close()
		buf := make([]byte, 65535)
		copy(buf, prefix)
		for {
			n, err := device.Read(buf[len(prefix):])
			if err != nil {
				return
			}
			refresh()
			if _, err = upstream.Write(buf[:len(prefix)+n]); err != nil {
				return
			}
		}
	}()
	buf := make([]byte, 65535)
	for {
		n, err := upstream.Read(buf)
		if err != nil {
			return
		}
		if !bytes.HasPrefix(buf[:n], prefix) {
			continue
		}
		refresh()
		if _, err = device.Write(buf[len(prefix):n]); err != nil {
			return
		}
	}
}

// Android's virtual resolver uses DNS over TCP through the same SOCKS pool.
// No host resolver or direct network fallback, even on TCP-only nodes.
func (g *gateway) dns(device net.Conn) {
	query := make([]byte, 65537)
	for {
		device.SetReadDeadline(time.Now().Add(8 * time.Second))
		n, err := device.Read(query[2:])
		if err != nil || n < 12 {
			return
		}
		binary.BigEndian.PutUint16(query, uint16(n))
		reply := g.resolve(query[:n+2])
		if reply != nil {
			if _, err = device.Write(reply); err != nil {
				return
			}
		}
	}
}

func (g *gateway) resolve(query []byte) []byte {
	if g.dnsFallback == nil {
		return g.resolveTCP(query, 10*time.Second, 5*time.Second)
	}
	// Some nodes accept the SOCKS handshake but silently drop TCP/53.
	// Leave enough of Android's query deadline for the same resolver over HTTPS.
	if reply := g.resolveTCP(query, time.Second, time.Second); reply != nil {
		return reply
	}
	return g.dnsFallback(query[2:])
}

func (g *gateway) resolveTCP(query []byte, dialTimeout, ioTimeout time.Duration) []byte {
	ctx, cancel := context.WithTimeout(context.Background(), dialTimeout)
	defer cancel()
	c, err := g.dialer.DialContext(ctx, "tcp", "1.1.1.1:53")
	if err != nil {
		return nil
	}
	defer c.Close()
	c.SetDeadline(time.Now().Add(ioTimeout))
	if _, err = c.Write(query); err != nil {
		return nil
	}
	var size [2]byte
	if _, err = io.ReadFull(c, size[:]); err != nil {
		return nil
	}
	reply := make([]byte, binary.BigEndian.Uint16(size[:]))
	if _, err = io.ReadFull(c, reply); err != nil || len(reply) < 12 || !bytes.Equal(reply[:2], query[2:4]) {
		return nil
	}
	return reply
}
