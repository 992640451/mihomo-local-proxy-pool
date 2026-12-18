//go:build !desktop

package main

import (
	"io"
	"os"
)

const firstPool = 17900

func controlStream() (*os.File, *os.File) { return os.Stdin, os.Stdout }

func monitorParent(reader io.Reader, ready bool) {
	if !ready {
		go func() { io.Copy(io.Discard, reader); os.Exit(0) }()
	}
}
