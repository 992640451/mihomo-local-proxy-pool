package main

import (
	"bytes"
	"context"
	"encoding/hex"
	"errors"
	"io"
	"net"
	"net/netip"
	"testing"
	"time"
)

func TestDatagramHeaders(t *testing.T) {
	for dst, want := range map[string]string{
		"8.8.8.8:53":        "00000001080808080035",
		"[2001:db8::1]:443": "0000000420010db800000000000000000000000101bb",
	} {
		if got := hex.EncodeToString(datagramHeader(netip.MustParseAddrPort(dst))); got != want {
			t.Fatalf("%s: %s", dst, got)
		}
	}
}

type testDialer struct {
	address string
	conn    net.Conn
}

func (d *testDialer) DialContext(_ context.Context, network, address string) (net.Conn, error) {
	if network != "tcp" {
		return nil, errors.New("expected TCP")
	}
	d.address = address
	return d.conn, nil
}
func TestVirtualResolversUseProxyAndValidateReply(t *testing.T) {
	for _, addr := range []netip.AddrPort{virtualDNS, virtualDNS6} {
		dial := &testDialer{}
		g := gateway{dialer: dial}
		if _, err := g.connect(addr); err != nil || dial.address != "1.1.1.1:53" {
			t.Fatalf("resolver %v: %s, %v", addr, dial.address, err)
		}
	}
	query := []byte{0, 12, 1, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	for _, valid := range []bool{true, false} {
		c, peer := net.Pipe()
		g := gateway{dialer: &testDialer{conn: c}}
		go func() {
			defer peer.Close()
			b := make([]byte, len(query))
			if _, err := io.ReadFull(peer, b); err != nil {
				return
			}
			if !valid {
				b[2]++
			}
			peer.Write(b)
		}()
		if got := g.resolve(query); valid != bytes.Equal(got, query[2:]) {
			t.Fatalf("unexpected DNS reply %v", got)
		}
	}
}

func TestDatagramsRejectUnrelatedReplies(t *testing.T) {
	relay, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer relay.Close()
	relay.SetDeadline(time.Now().Add(3 * time.Second))
	device, app := net.Pipe()
	defer app.Close()
	app.SetDeadline(time.Now().Add(3 * time.Second))
	g := gateway{relay: relay.LocalAddr().(*net.UDPAddr)}
	dst := netip.MustParseAddrPort("192.0.2.1:3478")
	go func() { defer device.Close(); g.datagrams(device, dst) }()
	payload := []byte("probe")
	if _, err := app.Write(payload); err != nil {
		t.Fatal(err)
	}
	b := make([]byte, 100)
	n, source, err := relay.ReadFromUDP(b)
	if err != nil || !bytes.Equal(b[:n], append(datagramHeader(dst), payload...)) {
		t.Fatal("bad forwarded datagram", err)
	}
	unrelated := append(datagramHeader(netip.MustParseAddrPort("192.0.2.2:3478")), []byte("wrong")...)
	relay.WriteToUDP(unrelated, source)
	relay.WriteToUDP(b[:n], source)
	response := make([]byte, 5)
	if _, err := io.ReadFull(app, response); err != nil || !bytes.Equal(response, payload) {
		t.Fatal("wrong reply", err)
	}
}
