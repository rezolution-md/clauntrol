package usage

import "time"

// Outcome of a fetch, for pacing.
type Outcome int

const (
	Success Outcome = iota
	RateLimited
	Failed
)

// Pacer decides when limits may be fetched, so the usage service is never hammered.
// Automatic fetches keep a minimum gap and back off after "too many requests"; a manual
// refresh skips the back-off but still cannot fire more than once every few seconds.
// It is stored in the shared cache, so every process on the machine shares one pace.
type Pacer struct {
	LastAttempt time.Time     `json:"lastAttempt"`
	HeldUntil   time.Time     `json:"heldUntil"`
	Backoff     time.Duration `json:"backoff"`
}

const (
	MinGap      = 60 * time.Second
	ManualGap   = 10 * time.Second
	Interval    = 300 * time.Second
	BaseBackoff = 300 * time.Second
	MaxBackoff  = 1800 * time.Second
)

// Begin reports whether a fetch may start now and, if so, notes the attempt.
func (p *Pacer) Begin(now time.Time, manual bool) bool {
	gap := MinGap
	if manual {
		gap = ManualGap
	}
	if !p.LastAttempt.IsZero() && now.Sub(p.LastAttempt) < gap {
		return false
	}
	if !manual && now.Before(p.HeldUntil) {
		return false
	}
	p.LastAttempt = now
	return true
}

func (p *Pacer) Finish(o Outcome, now time.Time) {
	switch o {
	case Success:
		p.Backoff, p.HeldUntil = 0, time.Time{}
	case RateLimited:
		if p.Backoff == 0 {
			p.Backoff = BaseBackoff
		} else if p.Backoff *= 2; p.Backoff > MaxBackoff {
			p.Backoff = MaxBackoff
		}
		p.HeldUntil = now.Add(p.Backoff)
	}
}
