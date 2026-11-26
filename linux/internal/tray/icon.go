package tray

import (
	"bytes"
	"image"
	"image/color"
	"image/png"
	"math"

	"github.com/rezolution-md/clauntrol/linux/internal/usage"
)

var (
	colTrack    = color.NRGBA{0x9a, 0x9a, 0x9a, 0x90}
	colNormal   = color.NRGBA{0xe8, 0xe8, 0xe8, 0xff} // light: most Linux panels are dark
	colWarn     = color.NRGBA{0xff, 0x9f, 0x0a, 0xff}
	colCritical = color.NRGBA{0xff, 0x45, 0x3a, 0xff}
	colDot      = color.NRGBA{0xd9, 0x77, 0x57, 0xff} // Claude's orange
)

// RingColor is the colour of the filled part of the ring for a percentage.
func RingColor(percent float64) color.NRGBA {
	switch usage.LevelFor(percent) {
	case usage.Critical:
		return colCritical
	case usage.Warn:
		return colWarn
	}
	return colNormal
}

// Icon draws the tray icon as a PNG: a ring filled clockwise from the top by the 5-hour
// percentage (nil draws an empty ring), with an orange dot when a session needs the user.
func Icon(size int, percent *float64, needsYou bool) []byte {
	img := image.NewNRGBA(image.Rect(0, 0, size, size))
	s := float64(size)
	cx, cy := s/2, s/2
	outer := s/2 - s*0.06
	width := s * 0.14
	inner := outer - width
	fraction := 0.0
	fill := colNormal
	if percent != nil {
		fraction = math.Max(0, math.Min(1, *percent/100))
		fill = RingColor(*percent)
	}
	// 4×4 supersampling for smooth edges.
	const ss = 4
	for y := 0; y < size; y++ {
		for x := 0; x < size; x++ {
			var track, filled int
			for sy := 0; sy < ss; sy++ {
				for sx := 0; sx < ss; sx++ {
					px := float64(x) + (float64(sx)+0.5)/ss - cx
					py := float64(y) + (float64(sy)+0.5)/ss - cy
					d := math.Hypot(px, py)
					if d < inner || d > outer {
						continue
					}
					// Angle measured clockwise from 12 o'clock, 0..1.
					a := math.Atan2(px, -py) / (2 * math.Pi)
					if a < 0 {
						a++
					}
					if a < fraction {
						filled++
					} else {
						track++
					}
				}
			}
			n := float64(ss * ss)
			c := blend(color.NRGBA{}, colTrack, float64(track)/n)
			c = blend(c, fill, float64(filled)/n)
			img.SetNRGBA(x, y, c)
		}
	}
	if needsYou {
		r := s * 0.2
		dx, dy := s-r-0.5, r+0.5 // top-right corner
		for y := 0; y < size; y++ {
			for x := 0; x < size; x++ {
				var in int
				for sy := 0; sy < ss; sy++ {
					for sx := 0; sx < ss; sx++ {
						px := float64(x) + (float64(sx)+0.5)/ss
						py := float64(y) + (float64(sy)+0.5)/ss
						if math.Hypot(px-dx, py-dy) <= r {
							in++
						}
					}
				}
				if in > 0 {
					img.SetNRGBA(x, y, blend(img.NRGBAAt(x, y), colDot, float64(in)/(ss*ss)))
				}
			}
		}
	}
	var buf bytes.Buffer
	_ = png.Encode(&buf, img)
	return buf.Bytes()
}

// blend lays colour top over base with the given coverage (0..1).
func blend(base, top color.NRGBA, coverage float64) color.NRGBA {
	if coverage <= 0 {
		return base
	}
	ta := float64(top.A) / 255 * coverage
	ba := float64(base.A) / 255
	a := ta + ba*(1-ta)
	if a == 0 {
		return color.NRGBA{}
	}
	mix := func(t, b uint8) uint8 {
		return uint8(math.Round((float64(t)*ta + float64(b)*ba*(1-ta)) / a))
	}
	return color.NRGBA{mix(top.R, base.R), mix(top.G, base.G), mix(top.B, base.B), uint8(math.Round(a * 255))}
}
