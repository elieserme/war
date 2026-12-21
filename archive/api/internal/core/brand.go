package core

import (
	_ "embed"
	"encoding/base64"
	"html/template"
)

// The marks of decisao.net, the same as the website's and the apps' (docs/branding): the logo
// drawn in currentColor, its rings (.brand-ring) and name (.brand-word) colored by the page,
// and the favicon: docs/branding/favicon.png (brand-favicon.png, in the pages) and its
// favicon.ico (brand-favicon.ico, at /favicon.ico), as in the website and the apps.
var (
	//go:embed brand-logo.svg
	brandLogo string
	//go:embed brand-favicon.png
	brandFavicon []byte
	// BrandFaviconICO is the favicon.ico of the website, at /favicon.ico: a browser asks for it
	// on any page of the API, also a JSON one
	//go:embed brand-favicon.ico
	BrandFaviconICO []byte
)

// BrandLogo is the logo to write inline in an HTML page
var BrandLogo = template.HTML(brandLogo)

// BrandFavicon is the favicon as a data URI, so the pages need no route of their own for it
var BrandFavicon = template.URL("data:image/png;base64," + base64.StdEncoding.EncodeToString(brandFavicon))

// Brand colors: the navy of the logo and, on dark backgrounds, a light tint of it
const (
	BrandNavy     = "#223170"
	BrandNavyDark = "#A9B4EA"
)
