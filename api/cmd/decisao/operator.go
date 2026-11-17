package main

import (
	"context"
	"crypto/rand"
	"encoding/base64"
	"errors"
	"flag"
	"fmt"
	"os"
	"strings"

	"github.com/google/uuid"

	"decisao/internal/core"
	"decisao/internal/platform"
	"decisao/internal/server"
)

// platformOperator is platform-operator --email --name: creates an operator of the platform
// (10 §3.1), the first one above all, since only an operator creates the others. The password
// comes from PLATFORM_OPERATOR_PASSWORD or, without it, is made and printed once; the second
// factor is set up at the first signin.
func platformOperator(args []string) error {
	flags := flag.NewFlagSet("platform-operator", flag.ContinueOnError)
	email := flags.String("email", "", "the e-mail of the operator")
	name := flags.String("name", "", "the name of the operator")
	if err := flags.Parse(args); err != nil {
		return err
	}
	if strings.TrimSpace(*email) == "" || strings.TrimSpace(*name) == "" {
		return errors.New("usage: platform-operator --email <e-mail> --name <name>")
	}
	password := os.Getenv("PLATFORM_OPERATOR_PASSWORD")
	made := password == ""
	if made {
		raw := make([]byte, 18)
		if _, err := rand.Read(raw); err != nil {
			return err
		}
		password = base64.RawURLEncoding.EncodeToString(raw)
	}
	normalized := core.NormalizeEmail(*email)
	if problems := core.PolicyErrors(&password, normalized); len(problems) > 0 {
		return fmt.Errorf("PLATFORM_OPERATOR_PASSWORD: %s", strings.Join(problems, " "))
	}
	settings, err := core.SettingsFromEnv()
	if err != nil {
		return err
	}
	settings.JobsEnabled = false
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
	if settings.MigrateAtStart {
		if err := server.Migrate(ctx, app); err != nil {
			return err
		}
	}
	tx, err := core.Begin(ctx, app, "", uuid.Nil)
	if err != nil {
		return err
	}
	defer tx.Close()
	id, err := platform.CreateAccount(tx, nil, app.Passwords, normalized, strings.TrimSpace(*name), password, core.PlatformOperator)
	if err != nil {
		return err
	}
	if err := tx.Commit(); err != nil {
		return err
	}
	fmt.Printf("Operator %s (%s) created.\n", normalized, id)
	if made {
		fmt.Printf("Password: %s\n(shown once; the authenticator app is set up at the first signin)\n", password)
	}
	return nil
}
