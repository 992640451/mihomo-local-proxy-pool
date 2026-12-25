//go:build desktop && windows

package main

import (
	"bytes"
	"io"
	"net"
	"net/http"
	"testing"
)

type dnsTransport func(*http.Request) (*http.Response, error)

func (f dnsTransport) RoundTrip(req *http.Request) (*http.Response, error) { return f(req) }

func TestDesktopDNSFallback(t *testing.T) {
	query := []byte{0, 12, 1, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0}
	for _, valid := range []bool{false, true} {
		c, peer := net.Pipe()
		peer.Close()
		dial := &testDialer{conn: c}
		g := gateway{dialer: dial}
		called := false
		client := &http.Client{Transport: dnsTransport(func(req *http.Request) (*http.Response, error) {
			called = true
			body, err := io.ReadAll(req.Body)
			if err != nil || !bytes.Equal(body, query[2:]) || req.URL.String() != "https://1.1.1.1/dns-query" || req.Method != "POST" {
				t.Fatal("invalid DNS over HTTPS request")
			}
			body[2] |= 0x80
			if !valid {
				body[0]++
			}
			return &http.Response{StatusCode: 200, Header: http.Header{"Content-Type": {"application/dns-message"}}, Body: io.NopCloser(bytes.NewReader(body))}, nil
		})}
		g.dnsFallback = func(q []byte) []byte { return resolveHTTPS(client, q) }
		reply := g.resolve(query)
		if !called || dial.address != "1.1.1.1:53" || (reply != nil) != valid {
			t.Fatalf("unexpected fallback, valid=%v, reply=%x", valid, reply)
		}
	}
}
