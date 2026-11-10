package main

import (
	"context"
	"fmt"
	"net"
	"sort"
	"time"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
	"decisao/internal/demo"
	"decisao/internal/server"
)

// seedDemo is seed-demo [options]: runs the seed against this process, listening on the
// loopback only and without the jobs, and prints the users once
func seedDemo(args []string) error {
	options, err := demo.Parse(args)
	if err != nil {
		return err
	}
	settings, err := core.SettingsFromEnv()
	if err != nil {
		return err
	}
	settings.JobsEnabled = false
	// The seed calls the API on the loopback, by 127.0.0.1: not by the domain of API_DOMAIN
	settings.APIDomains = nil
	ctx := context.Background()
	db, err := core.Connect(ctx, settings)
	if err != nil {
		return err
	}
	defer db.Pool.Close()
	app, err := server.Build(settings, db)
	if err != nil {
		return err
	}
	if err := server.Sync(ctx, app); err != nil {
		return err
	}
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		return fmt.Errorf("listen: %w", err)
	}
	e := server.App(app)
	go func() { _ = e.Listener(listener, fiber.ListenConfig{DisableStartupMessage: true}) }()
	defer e.Shutdown() //nolint:errcheck // the demo ran; whatever failed stops the seed only
	core.Held.Store(true)
	started := time.Now()
	outcome, err := demo.Run(ctx, "http://"+listener.Addr().String(), db, options, true)
	if err != nil {
		return err
	}
	fmt.Printf("\nDemo company %s (%s) in %ds\n", outcome.CompanyID, outcome.TradeName, int(time.Since(started).Seconds()))
	for _, name := range sortedKeys(outcome.Counts) {
		fmt.Printf("  %s: %d\n", name, outcome.Counts[name])
	}
	fmt.Println("\nUsers (the password is shown only now):")
	for _, user := range outcome.Users {
		fmt.Printf("  %-13s %s\n", user.Role, user.Email)
	}
	fmt.Printf("  %-13s %s\n", "password", outcome.Password)
	return nil
}

func sortedKeys(m map[string]int64) []string {
	keys := make([]string, 0, len(m))
	for k := range m {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	return keys
}
