package util

import (
	_ "embed"
	"encoding/json"
	"strings"

	"github.com/gofiber/fiber/v3"

	"decisao/internal/core"
)

// The national service list of the NFS-e (11 §11.2): the códigos de tributação nacional of 6
// digits (item, subitem and desdobro), from ANEXO_B-NBS2-LISTA_SERVICO_NACIONAL-SNNFSe-v1.01-20260122
// of the portal of the NFS-e

//go:embed servicecodes.json
var serviceCodesJSON []byte

// ServiceCode is a code of the national list, with its description and the one of its item
type ServiceCode struct {
	Code        string `json:"code"`
	Description string `json:"description"`
	Item        string `json:"item"`
	// The description and the item without accents, in lower case, for the search
	folded string
}

var (
	serviceCodes  []ServiceCode
	serviceByCode = map[string]*ServiceCode{}
)

func init() {
	if err := json.Unmarshal(serviceCodesJSON, &serviceCodes); err != nil {
		panic("servicecodes.json: " + err.Error())
	}
	for i := range serviceCodes {
		c := &serviceCodes[i]
		c.folded = Fold(c.Description + " " + c.Item)
		serviceByCode[c.Code] = c
	}
}

var accents = strings.NewReplacer("á", "a", "à", "a", "â", "a", "ã", "a", "ä", "a", "é", "e", "è", "e", "ê", "e",
	"ë", "e", "í", "i", "ì", "i", "î", "i", "ï", "i", "ó", "o", "ò", "o", "ô", "o", "õ", "o", "ö", "o", "ú", "u",
	"ù", "u", "û", "u", "ü", "u", "ç", "c", "ñ", "n")

// Fold is a text in lower case and without the accents of Portuguese
func Fold(text string) string { return accents.Replace(strings.ToLower(text)) }

// NormalizeServiceCode is the digits of a code as typed ("01.05.01" → "010501")
func NormalizeServiceCode(text string) string {
	var b strings.Builder
	for _, r := range text {
		if r >= '0' && r <= '9' {
			b.WriteRune(r)
		}
	}
	return b.String()
}

// FindServiceCode is the code of the list, typed with or without the dots
func FindServiceCode(text string) (*ServiceCode, bool) {
	c, ok := serviceByCode[NormalizeServiceCode(text)]
	return c, ok
}

// SearchServiceCodes are up to limit codes starting with the digits of q (with or without dots),
// or whose description has every word of q; without q, the first ones
func SearchServiceCodes(q string, limit int) []ServiceCode {
	q = strings.TrimSpace(q)
	found := []ServiceCode{}
	digits := NormalizeServiceCode(q)
	byCode := digits != "" && strings.Trim(q, "0123456789. -") == ""
	words := strings.Fields(Fold(q))
	for _, c := range serviceCodes {
		match := true
		switch {
		case byCode:
			match = strings.HasPrefix(c.Code, digits)
		default:
			for _, w := range words {
				if !strings.Contains(c.folded, w) {
					match = false
					break
				}
			}
		}
		if match {
			found = append(found, c)
			if len(found) == limit {
				break
			}
		}
	}
	return found
}

func serviceCodeView(c ServiceCode) *core.Object {
	return core.Obj("code", c.Code, "description", c.Description, "item", c.Item)
}

// serviceCodeRoutes are GET /v1/utils/service-codes?q= and /v1/utils/service-codes/{code}
func serviceCodeRoutes(app *core.App, e *core.Router) {
	e.GET("/v1/utils/service-codes", func(c fiber.Ctx) error {
		if _, err := app.Authenticate(c); err != nil {
			return err
		}
		q, _ := core.OriginOf(c).Param("q")
		list := []any{}
		for _, code := range SearchServiceCodes(q, 20) {
			list = append(list, serviceCodeView(code))
		}
		return core.OK(c, list)
	})
	e.GET("/v1/utils/service-codes/:code", func(c fiber.Ctx) error {
		if _, err := app.Authenticate(c); err != nil {
			return err
		}
		code, ok := FindServiceCode(c.Params("code"))
		if !ok {
			return core.NotFound()
		}
		return core.OK(c, serviceCodeView(*code))
	})
}
