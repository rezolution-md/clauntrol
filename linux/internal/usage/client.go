package usage

import (
	"bytes"
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net/http"
	"strings"
	"time"
)

const (
	UsageURL = "https://api.anthropic.com/api/oauth/usage"
	TokenURL = "https://platform.claude.com/v1/oauth/token"
	ClientID = "9d1c250a-e61b-44d9-88ed-5944d1962f5e"
	// A login this close to expiry is treated as expired.
	expiryMargin = 60 * time.Second
)

// Errors carry no strings from the login, so a token can never leak through one.
var (
	ErrNoLogin      = errors.New("no Claude Code login found")
	ErrLoginExpired = errors.New("Claude Code login has expired")
	ErrOffline      = errors.New("offline")
	ErrUnreadable   = errors.New("couldn't read the usage reply")
)

type HTTPError struct{ Code int }

func (e HTTPError) Error() string { return fmt.Sprintf("usage service returned %d", e.Code) }

type RenewalFailed struct{ Code int }

func (e RenewalFailed) Error() string { return fmt.Sprintf("couldn't renew the login (%d)", e.Code) }

// Store holds the Claude Code login (the whole credentials file).
type Store interface {
	Read() ([]byte, error)
	Write([]byte) error
}

// Doer sends one request and returns the body and status. It errors only when no reply came.
type Doer interface {
	Do(req *http.Request) ([]byte, int, error)
}

// HTTPDoer is the real network.
type HTTPDoer struct{ Client *http.Client }

func (d HTTPDoer) Do(req *http.Request) ([]byte, int, error) {
	c := d.Client
	if c == nil {
		c = &http.Client{Timeout: 20 * time.Second}
	}
	resp, err := c.Do(req)
	if err != nil {
		return nil, 0, err
	}
	defer resp.Body.Close()
	b, err := io.ReadAll(io.LimitReader(resp.Body, 4<<20))
	return b, resp.StatusCode, err
}

// Client fetches the limits with the stored login, renewing it only when allowed.
type Client struct {
	Store        Store
	HTTP         Doer
	AllowRenewal bool
	Now          func() time.Time
	// Pending is a renewed login the store has not accepted yet. The login it replaced is
	// no longer valid, so it is used instead of the stored one, and saved again on every
	// fetch until a save succeeds. The caller keeps it between runs.
	Pending []byte
}

// SaveWarning reports that a renewed login is still waiting to be saved.
func (c *Client) SaveWarning() bool { return c.Pending != nil }

func (c *Client) now() time.Time {
	if c.Now != nil {
		return c.Now()
	}
	return time.Now()
}

// Fetch reads the limits. With renewal on, an expired login (or a 401) is renewed once.
func (c *Client) Fetch(ctx context.Context) (Snapshot, error) {
	var item []byte
	if c.Pending != nil {
		item = c.Pending
		if c.Store.Write(item) == nil {
			c.Pending = nil
		}
	} else {
		var err error
		if item, err = c.Store.Read(); err != nil {
			return Snapshot{}, ErrNoLogin
		}
	}
	login, err := parseLogin(item)
	if err != nil {
		return Snapshot{}, err
	}
	renewed := false
	if login.ExpiresAt.Sub(c.now()) <= expiryMargin {
		if item, login, err = c.renew(ctx, item, login); err != nil {
			return Snapshot{}, err
		}
		renewed = true
	}
	body, status, err := c.getUsage(ctx, login)
	if err != nil {
		return Snapshot{}, err
	}
	if status == 401 && !renewed {
		if _, login, err = c.renew(ctx, item, login); err != nil {
			return Snapshot{}, err
		}
		if body, status, err = c.getUsage(ctx, login); err != nil {
			return Snapshot{}, err
		}
	}
	if status != 200 {
		if status == 401 && !c.AllowRenewal {
			return Snapshot{}, ErrLoginExpired
		}
		return Snapshot{}, HTTPError{status}
	}
	snap, err := Parse(body, c.now())
	if err != nil {
		return Snapshot{}, ErrUnreadable
	}
	return snap, nil
}

func (c *Client) getUsage(ctx context.Context, l login) ([]byte, int, error) {
	req, _ := http.NewRequestWithContext(ctx, http.MethodGet, UsageURL, nil)
	req.Header.Set("Authorization", "Bearer "+l.AccessToken)
	req.Header.Set("anthropic-beta", "oauth-2025-04-20")
	body, status, err := c.HTTP.Do(req)
	if err != nil {
		return nil, 0, ErrOffline
	}
	return body, status, nil
}

func (c *Client) renew(ctx context.Context, item []byte, l login) ([]byte, login, error) {
	// `claude` may have renewed in the meantime; this check is read-only, so it always runs.
	if fresh, err := c.Store.Read(); err == nil && c.Pending == nil {
		if other, err := parseLogin(fresh); err == nil && other.AccessToken != l.AccessToken &&
			other.ExpiresAt.Sub(c.now()) > expiryMargin {
			return fresh, other, nil
		}
	}
	if !c.AllowRenewal {
		return nil, login{}, ErrLoginExpired
	}
	if l.RefreshToken == "" {
		return nil, login{}, ErrNoLogin
	}
	payload := map[string]any{"grant_type": "refresh_token", "refresh_token": l.RefreshToken, "client_id": ClientID}
	if len(l.Scopes) > 0 {
		payload["scope"] = strings.Join(l.Scopes, " ")
	}
	b, _ := json.Marshal(payload)
	req, _ := http.NewRequestWithContext(ctx, http.MethodPost, TokenURL, bytes.NewReader(b))
	req.Header.Set("Content-Type", "application/json")
	body, status, err := c.HTTP.Do(req)
	if err != nil {
		return nil, login{}, ErrOffline
	}
	var reply struct {
		AccessToken  string  `json:"access_token"`
		RefreshToken string  `json:"refresh_token"`
		ExpiresIn    float64 `json:"expires_in"`
	}
	if status != 200 || json.Unmarshal(body, &reply) != nil || reply.AccessToken == "" {
		return nil, login{}, RenewalFailed{status}
	}
	if reply.ExpiresIn == 0 {
		reply.ExpiresIn = 3600
	}
	updated := login{AccessToken: reply.AccessToken, RefreshToken: reply.RefreshToken, Scopes: l.Scopes,
		ExpiresAt: c.now().Add(time.Duration(reply.ExpiresIn * float64(time.Second)))}
	if updated.RefreshToken == "" {
		updated.RefreshToken = l.RefreshToken
	}
	newItem, err := updated.mergeInto(item)
	if err != nil {
		return nil, login{}, err
	}
	if c.Store.Write(newItem) != nil {
		c.Pending = newItem
	}
	return newItem, updated, nil
}

type login struct {
	AccessToken  string
	RefreshToken string
	ExpiresAt    time.Time
	Scopes       []string
}

func parseLogin(item []byte) (login, error) {
	var root struct {
		OAuth *struct {
			AccessToken  string   `json:"accessToken"`
			RefreshToken string   `json:"refreshToken"`
			ExpiresAt    float64  `json:"expiresAt"`
			Scopes       []string `json:"scopes"`
		} `json:"claudeAiOauth"`
	}
	if json.Unmarshal(item, &root) != nil || root.OAuth == nil || root.OAuth.AccessToken == "" {
		return login{}, ErrNoLogin
	}
	o := root.OAuth
	return login{AccessToken: o.AccessToken, RefreshToken: o.RefreshToken, Scopes: o.Scopes,
		ExpiresAt: time.UnixMilli(int64(o.ExpiresAt))}, nil
}

// mergeInto replaces only the three login fields in the stored item and keeps the rest.
func (l login) mergeInto(item []byte) ([]byte, error) {
	var root map[string]json.RawMessage
	if json.Unmarshal(item, &root) != nil {
		return nil, ErrNoLogin
	}
	var oauth map[string]json.RawMessage
	if json.Unmarshal(root["claudeAiOauth"], &oauth) != nil {
		return nil, ErrNoLogin
	}
	set := func(k string, v any) { b, _ := json.Marshal(v); oauth[k] = b }
	set("accessToken", l.AccessToken)
	set("refreshToken", l.RefreshToken)
	set("expiresAt", l.ExpiresAt.UnixMilli())
	b, _ := json.Marshal(oauth)
	root["claudeAiOauth"] = b
	return json.Marshal(root)
}
