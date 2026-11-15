// Package testpg is the PostgreSQL of the tests: an embedded PostgreSQL 18.6, from the
// binaries in ~/.cache/embedded-postgres-go (downloaded on the first run), on Linux, macOS and
// Windows. The tests import it, and cmd/dev for the dev database of Atlas.
package testpg

import (
	"fmt"
	"net"
	"os"
	"path/filepath"
	"time"

	embeddedpostgres "github.com/fergusstrange/embedded-postgres"
)

// Start starts a PostgreSQL under dir on a free port, with the settings of params, and returns
// the URL of its superuser (postgres:postgres) and how to stop it
func Start(dir string, params map[string]string) (string, func(), error) {
	home, _ := os.UserHomeDir()
	var err error
	// The packages of `go test ./...` run in parallel, and on the first run each downloads the
	// binaries into the same cache: on Windows the rename of the second fails while the first
	// holds the file. The second try finds the binaries in the cache.
	for attempt := 1; attempt <= 5; attempt++ {
		port, perr := freePort()
		if perr != nil {
			return "", nil, perr
		}
		run := filepath.Join(dir, fmt.Sprintf("pg%d", attempt))
		pg := embeddedpostgres.NewDatabase(embeddedpostgres.DefaultConfig().
			Version(embeddedpostgres.PostgresVersion("18.6.0")).
			// UTF-8 under the C locale on every OS: on Windows initdb otherwise takes the code
			// page of the machine (WIN1252), where the accents of the search do not round-trip
			Encoding("UTF8").Locale("C").
			Port(port).
			CachePath(filepath.Join(home, ".cache", "embedded-postgres-go") + "/").
			RuntimePath(filepath.Join(run, "runtime")).
			DataPath(filepath.Join(run, "data")).
			BinariesPath(filepath.Join(run, "bin")).
			StartParameters(params).
			Logger(nil))
		if err = pg.Start(); err == nil {
			return fmt.Sprintf("postgres://postgres:postgres@localhost:%d/postgres", port), func() { pg.Stop() }, nil
		}
		time.Sleep(time.Duration(attempt) * 3 * time.Second)
	}
	return "", nil, err
}

func freePort() (uint32, error) {
	l, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		return 0, err
	}
	defer l.Close()
	return uint32(l.Addr().(*net.TCPAddr).Port), nil
}
