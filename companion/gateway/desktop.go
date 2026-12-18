//go:build desktop && windows

package main

import (
	"io"
	"os"
	"regexp"
)

const firstPool = 29600

// A synchronous Windows pipe serializes reads and writes. Send readiness
// before waiting for EOF. The Job Object covers the handshake itself.
func monitorParent(reader io.Reader, ready bool) {
	if ready {
		go func() { io.Copy(io.Discard, reader); os.Exit(0) }()
	}
}

// Only the pipe name crosses the command line. The desktop checks the client
// PID before sending a session key over this user-only pipe.
func controlStream() (*os.File, *os.File) {
	if len(os.Args) != 2 || !regexp.MustCompile("^ppm-vpn-[a-f0-9]{32}$").MatchString(os.Args[1]) {
		os.Exit(1)
	}
	pipe, err := os.OpenFile("\\\\.\\pipe\\"+os.Args[1], os.O_RDWR, 0)
	if err != nil {
		os.Exit(1)
	}
	return pipe, pipe
}
