//go:build !desktop

package main

import (
	"io"
	"os"
)

const firstPool = 17900

// The bridge keeps its original DNS-over-TCP path and timeouts.
func (g *gateway) configureResolver() {}

func controlStream() (*os.File, *os.File) { return os.Stdin, os.Stdout }

func monitorParent(reader io.Reader, ready bool) {
	if !ready {
		go func() { io.Copy(io.Discard, reader); os.Exit(0) }()
	}
}
