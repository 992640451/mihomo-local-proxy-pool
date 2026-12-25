//go:build desktop && windows

package main

import (
	"bytes"
	"io"
	"net/http"
	"time"
)

func (g *gateway) configureResolver() {
	// Never inherit HTTP_PROXY, use the host resolver or follow redirects.
	client := &http.Client{
		Transport: &http.Transport{
			DialContext:       g.dialer.DialContext,
			ForceAttemptHTTP2: true,
			IdleConnTimeout:   45 * time.Second,
		},
		Timeout:       2500 * time.Millisecond,
		CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse },
	}
	g.dnsFallback = func(query []byte) []byte {
		return resolveHTTPS(client, query)
	}
}

func resolveHTTPS(client *http.Client, query []byte) []byte {
	const media = "application/dns-message"
	req, err := http.NewRequest(http.MethodPost, "https://1.1.1.1/dns-query", bytes.NewReader(query))
	if err != nil {
		return nil
	}
	req.Header.Set("Accept", media)
	req.Header.Set("Content-Type", media)
	res, err := client.Do(req)
	if err != nil {
		return nil
	}
	defer res.Body.Close()
	if res.StatusCode != http.StatusOK || res.Header.Get("Content-Type") != media {
		return nil
	}
	reply, err := io.ReadAll(io.LimitReader(res.Body, 65536))
	if err != nil || len(reply) < 12 || len(reply) > 65535 || reply[2]&0x80 == 0 || !bytes.Equal(query[:2], reply[:2]) {
		return nil
	}
	return reply
}
