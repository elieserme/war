// Command dev is the local development loop of the API (not part of the image):
//
//	go run ./cmd/dev keys          # dev/jwt/jwt-private.pem and jwt-public.pem, if missing
//	go run ./cmd/dev watch         # build and run the API, again on every change of the code
//	go run ./cmd/dev seed [args]   # seed-demo against the dev database
//	go run ./cmd/dev fmtcheck      # fails when gofmt would change a file
//	go run ./cmd/dev openapi FILE  # the OpenAPI document of the API, without a database
//	go run ./cmd/dev atlas ARGS    # atlas ARGS --env local, on an embedded dev database
//
// Every command runs the API with the dev settings (devDefaults), each taken only when the
// variable is not set already, and with the lines of dev/dev.env (KEY=VALUE, gitignored) above
// both: dev/dev.env is where a local choice goes, such as S3 instead of the memory storage.
// The mise tasks of mise.toml call these commands.
package main

import (
	"bufio"
	"context"
	"crypto/rand"
	"crypto/rsa"
	"crypto/x509"
	"encoding/pem"
	"fmt"
	"io/fs"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"runtime"
	"strings"
	"time"

	"github.com/jackc/pgx/v5"

	"decisao/db"
	"decisao/internal/core"
	"decisao/internal/docs"
	"decisao/internal/server"
	"decisao/internal/testpg"
)

// The dev settings: the database of docker-compose.yml, the keys of `dev keys`, files in
// memory, e-mails in the log, CORS for the admin and the frontend on Vite
var devDefaults = [][2]string{
	{"DATABASE_URL", "postgres://decisao:decisao@localhost:5432/decisao"},
	{"JWT_PRIVATE_KEY_LOCATION", filepath.Join("dev", "jwt", "jwt-private.pem")},
	{"JWT_PUBLIC_KEY_LOCATION", filepath.Join("dev", "jwt", "jwt-public.pem")},
	{"STORAGE_BACKEND", "memory"},
	{"MAIL_MOCK", "true"},
	{"CORS_ENABLED", "true"},
}

// The password of the companies of `dev seed`, unless --password is given
const seedPassword = "senhademo1"

func main() {
	if len(os.Args) < 2 {
		usage()
	}
	var err error
	switch os.Args[1] {
	case "keys":
		err = keys()
	case "watch":
		err = watch()
	case "seed":
		err = seed(os.Args[2:])
	case "fmtcheck":
		err = fmtcheck()
	case "openapi":
		if len(os.Args) != 3 {
			usage()
		}
		err = openapi(os.Args[2])
	case "atlas":
		if len(os.Args) < 3 {
			usage()
		}
		err = atlas(os.Args[2:])
	default:
		usage()
	}
	if err != nil {
		fmt.Fprintln(os.Stderr, "dev:", err)
		os.Exit(1)
	}
}

func usage() {
	fmt.Fprintln(os.Stderr, "usage: go run ./cmd/dev keys | watch | seed [seed-demo options] | fmtcheck | openapi FILE | atlas ARGS")
	os.Exit(2)
}

// fmtcheck fails when gofmt would change a file (gofmt -l only lists them)
func fmtcheck() error {
	out, err := exec.Command("gofmt", "-l", ".").CombinedOutput()
	if err != nil {
		return fmt.Errorf("gofmt: %v\n%s", err, out)
	}
	if files := strings.TrimSpace(string(out)); files != "" {
		return fmt.Errorf("not gofmt-ed (mise run fmt):\n%s", files)
	}
	return nil
}

// openapi writes the OpenAPI document the API serves at /openapi/v1.json: the routes only
// need the settings, so no database, keys or storage
func openapi(file string) error {
	settings, err := core.SettingsFrom(func(string) string { return "" })
	if err != nil {
		return err
	}
	server.Fiber(&core.App{Settings: settings})
	if err := os.MkdirAll(filepath.Dir(file), 0o755); err != nil {
		return err
	}
	return os.WriteFile(file, docs.Document, 0o644)
}

// atlas runs atlas args --env local with its dev database (ATLAS_DEV_URL, atlas.hcl): an
// embedded PostgreSQL 18 (internal/testpg, no Docker) with db/prelude.sql applied, since
// db/schema.sql and the migrations use its extensions and functions, which the free Atlas
// neither creates nor diffs. Thrown away at the end. The URL is scoped to the schema public:
// scoped to the database, Atlas would drop the whole schema between its steps, and the
// prelude with it.
func atlas(args []string) error {
	dir, err := os.MkdirTemp("", "decisao-atlas-")
	if err != nil {
		return err
	}
	defer os.RemoveAll(dir)
	url, stop, err := testpg.Start(dir, nil)
	if err != nil {
		return fmt.Errorf("the dev database of Atlas: %w", err)
	}
	defer stop()
	ctx := context.Background()
	conn, err := pgx.Connect(ctx, url)
	if err != nil {
		return err
	}
	_, err = conn.Exec(ctx, "create database dev")
	conn.Close(ctx)
	if err != nil {
		return err
	}
	dev := strings.TrimSuffix(url, "/postgres") + "/dev?sslmode=disable&search_path=public"
	if conn, err = pgx.Connect(ctx, dev); err != nil {
		return err
	}
	_, err = conn.Exec(ctx, db.Prelude)
	conn.Close(ctx)
	if err != nil {
		return fmt.Errorf("db/prelude.sql: %w", err)
	}
	cmd := exec.Command("atlas", append(args, "--env", "local")...)
	cmd.Env = append(os.Environ(), "ATLAS_DEV_URL="+dev)
	cmd.Stdin, cmd.Stdout, cmd.Stderr = os.Stdin, os.Stdout, os.Stderr
	return cmd.Run()
}

// environment is the environment of the API: this process's, then dev/dev.env, then the dev
// defaults for what is still unset
func environment() ([]string, error) {
	values := map[string]string{}
	var order []string
	set := func(k, v string) {
		if _, ok := values[k]; !ok {
			order = append(order, k)
		}
		values[k] = v
	}
	for _, kv := range os.Environ() {
		if k, v, ok := strings.Cut(kv, "="); ok && k != "" {
			set(k, v)
		}
	}
	if f, err := os.Open(filepath.Join("dev", "dev.env")); err == nil {
		defer f.Close()
		scanner := bufio.NewScanner(f)
		for n := 1; scanner.Scan(); n++ {
			line := strings.TrimSpace(scanner.Text())
			if line == "" || strings.HasPrefix(line, "#") {
				continue
			}
			k, v, ok := strings.Cut(strings.TrimPrefix(line, "export "), "=")
			if !ok {
				return nil, fmt.Errorf("dev/dev.env:%d: not KEY=VALUE", n)
			}
			set(strings.TrimSpace(k), strings.Trim(strings.TrimSpace(v), `"'`))
		}
		if err := scanner.Err(); err != nil {
			return nil, err
		}
	} else if !os.IsNotExist(err) {
		return nil, err
	}
	for _, d := range devDefaults {
		if values[d[0]] == "" {
			set(d[0], d[1])
		}
	}
	env := make([]string, 0, len(order))
	for _, k := range order {
		env = append(env, k+"="+values[k])
	}
	return env, nil
}

// keys writes an RSA key pair for the JWTs of development, unless both files exist
func keys() error {
	private := filepath.Join("dev", "jwt", "jwt-private.pem")
	public := filepath.Join("dev", "jwt", "jwt-public.pem")
	if exists(private) && exists(public) {
		return nil
	}
	key, err := rsa.GenerateKey(rand.Reader, 2048)
	if err != nil {
		return err
	}
	der, err := x509.MarshalPKCS8PrivateKey(key)
	if err != nil {
		return err
	}
	pub, err := x509.MarshalPKIXPublicKey(&key.PublicKey)
	if err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Dir(private), 0o700); err != nil {
		return err
	}
	if err := os.WriteFile(private, pem.EncodeToMemory(&pem.Block{Type: "PRIVATE KEY", Bytes: der}), 0o600); err != nil {
		return err
	}
	if err := os.WriteFile(public, pem.EncodeToMemory(&pem.Block{Type: "PUBLIC KEY", Bytes: pub}), 0o644); err != nil {
		return err
	}
	fmt.Println("dev: wrote", private, "and", public)
	return nil
}

func exists(path string) bool {
	_, err := os.Stat(path)
	return err == nil
}

// binary is where the API is built: one file for watch and one for seed, so a seed does not
// replace the binary of a running watch
func binary(name string) string {
	name = filepath.Join("dev", "bin", name)
	if runtime.GOOS == "windows" {
		name += ".exe"
	}
	return name
}

func build(name string) error {
	cmd := exec.Command("go", "build", "-o", binary(name), "./cmd/decisao")
	cmd.Stdout, cmd.Stderr = os.Stdout, os.Stderr
	return cmd.Run()
}

func start(name string, env []string, args ...string) (*exec.Cmd, error) {
	cmd := exec.Command(binary(name), args...)
	cmd.Env = env
	cmd.Stdin, cmd.Stdout, cmd.Stderr = os.Stdin, os.Stdout, os.Stderr
	return cmd, cmd.Start()
}

// seed builds the API and runs seed-demo with the dev settings
func seed(args []string) error {
	if err := keys(); err != nil {
		return err
	}
	env, err := environment()
	if err != nil {
		return err
	}
	if err := build("seed"); err != nil {
		return err
	}
	hasPassword := false
	for _, a := range args {
		hasPassword = hasPassword || a == "--password"
	}
	if !hasPassword {
		args = append(args, "--password", seedPassword)
	}
	cmd, err := start("seed", env, append([]string{"seed-demo"}, args...)...)
	if err != nil {
		return err
	}
	return cmd.Wait()
}

// The files whose change rebuilds the API: the code, and what it embeds (the SQL of the
// migrations, docs/custom.json, the HTML pages)
var watched = map[string]bool{".go": true, ".sql": true, ".json": true, ".html": true, ".sum": true, ".mod": true}

// snapshot is the latest modification time among the watched files, and their count (a
// deleted file changes it)
func snapshot() (time.Time, int) {
	var latest time.Time
	count := 0
	settings := filepath.Join("dev", "dev.env")
	for _, root := range []string{"cmd", "internal", "db", "go.mod", "go.sum", settings} {
		filepath.WalkDir(root, func(path string, d fs.DirEntry, err error) error {
			if err != nil || d.IsDir() || (!watched[filepath.Ext(path)] && path != settings) {
				return nil
			}
			if info, err := d.Info(); err == nil {
				count++
				if info.ModTime().After(latest) {
					latest = info.ModTime()
				}
			}
			return nil
		})
	}
	return latest, count
}

// watch builds and runs the API, and on a change of the code or of dev/dev.env builds it
// again and, if the build passes, restarts it (a failed build leaves the running API as it
// was)
func watch() error {
	if err := keys(); err != nil {
		return err
	}
	interrupt := make(chan os.Signal, 1)
	signal.Notify(interrupt, os.Interrupt)
	var api *exec.Cmd
	stop := func() {
		if api != nil && api.Process != nil {
			api.Process.Kill()
			api.Wait()
			api = nil
		}
	}
	defer stop()
	latest, count := time.Time{}, -1
	for {
		if l, c := snapshot(); !l.Equal(latest) || c != count {
			if count >= 0 {
				fmt.Println("\ndev: change seen, building...")
			}
			latest, count = l, c
			env, err := environment()
			if err != nil {
				fmt.Println("dev:", err, "- waiting for the next change")
			} else if err := build("decisao"); err != nil {
				fmt.Println("dev: the build failed; waiting for the next change")
			} else {
				stop()
				if api, err = start("decisao", env); err != nil {
					return err
				}
				fmt.Println("dev: API running (pid", api.Process.Pid, ") - Ctrl+C to stop")
			}
		}
		select {
		case <-interrupt:
			return nil
		case <-time.After(500 * time.Millisecond):
		}
	}
}
