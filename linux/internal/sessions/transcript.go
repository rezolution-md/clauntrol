package sessions

import (
	"bufio"
	"bytes"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"
)

// tailBytes is how much of the end of a transcript is read to find the last message.
const tailBytes = 512 * 1024

var nonAlnum = regexp.MustCompile(`[^a-zA-Z0-9]`)

// ProjectDirName is how Claude Code names a project's transcript folder: every character
// that is not a letter or digit becomes "-".
func ProjectDirName(cwd string) string { return nonAlnum.ReplaceAllString(cwd, "-") }

func (r *Reader) lastAssistant(sessionID, cwd string) (string, time.Time, bool) {
	if sessionID == "" {
		return "", time.Time{}, false
	}
	projects := filepath.Join(r.ConfigDir, "projects")
	name := sessionID + ".jsonl"
	if cwd != "" {
		if text, at, ok := LastAssistantText(filepath.Join(projects, ProjectDirName(cwd), name)); ok {
			return text, at, true
		}
	}
	matches, _ := filepath.Glob(filepath.Join(projects, "*", name))
	for _, m := range matches {
		if text, at, ok := LastAssistantText(m); ok {
			return text, at, true
		}
	}
	return "", time.Time{}, false
}

// LastAssistantText returns the text of the last assistant message in a transcript, if
// the conversation ended on one (a later user message means the turn is not over).
func LastAssistantText(path string) (string, time.Time, bool) {
	f, err := os.Open(path)
	if err != nil {
		return "", time.Time{}, false
	}
	defer f.Close()
	if info, err := f.Stat(); err == nil && info.Size() > tailBytes {
		_, _ = f.Seek(info.Size()-tailBytes, io.SeekStart)
	}
	data, err := io.ReadAll(f)
	if err != nil {
		return "", time.Time{}, false
	}

	type content struct {
		Type string `json:"type"`
		Text string `json:"text"`
	}
	type entry struct {
		Type        string    `json:"type"`
		IsSidechain bool      `json:"isSidechain"`
		IsMeta      bool      `json:"isMeta"`
		Timestamp   time.Time `json:"timestamp"`
		Message     struct {
			Content json.RawMessage `json:"content"`
		} `json:"message"`
	}

	var text string
	var at time.Time
	found := false
	sc := bufio.NewScanner(bytes.NewReader(data))
	sc.Buffer(make([]byte, 1024*1024), 16*1024*1024)
	for sc.Scan() {
		var e entry
		if json.Unmarshal(sc.Bytes(), &e) != nil || e.IsSidechain {
			continue // includes a partial first line after seeking
		}
		switch e.Type {
		case "assistant":
			var parts []content
			if json.Unmarshal(e.Message.Content, &parts) != nil {
				continue
			}
			var b strings.Builder
			for _, p := range parts {
				if p.Type == "text" && strings.TrimSpace(p.Text) != "" {
					if b.Len() > 0 {
						b.WriteString("\n")
					}
					b.WriteString(p.Text)
				}
			}
			if b.Len() > 0 {
				text, at, found = b.String(), e.Timestamp, true
			}
		case "user":
			// A user prompt starts a new turn; tool results and app notes (isMeta) do not.
			if !e.IsMeta && isPrompt(e.Message.Content) {
				found = false
			}
		}
	}
	return text, at, found
}

// isPrompt tells a typed prompt (a string, or text/image parts) from tool results.
func isPrompt(raw json.RawMessage) bool {
	var s string
	if json.Unmarshal(raw, &s) == nil {
		return strings.TrimSpace(s) != ""
	}
	var parts []struct {
		Type string `json:"type"`
	}
	if json.Unmarshal(raw, &parts) != nil {
		return false
	}
	for _, p := range parts {
		if p.Type == "tool_result" {
			return false
		}
	}
	return len(parts) > 0
}

var trailingNoise = regexp.MustCompile("[\\s*_`\"'”’)\\]]+$")

// QuestionLine reports whether a message ends with a question, and returns that question:
// the last non-empty line, cleaned of markdown emphasis and closing quotes or brackets.
func QuestionLine(text string) (string, bool) {
	lines := strings.Split(strings.TrimSpace(text), "\n")
	for i := len(lines) - 1; i >= 0; i-- {
		line := strings.TrimSpace(lines[i])
		if line == "" {
			continue
		}
		cleaned := trailingNoise.ReplaceAllString(line, "")
		if !strings.HasSuffix(cleaned, "?") {
			return "", false
		}
		return lastSentence(cleanLine(line)), true
	}
	return "", false
}

// lastSentence keeps only the final sentence of a line, so a paragraph that ends with a
// question shows just the question.
func lastSentence(line string) string {
	body := strings.TrimRight(line, "?*_`\"'”’)] ")
	cut := -1
	for _, sep := range []string{". ", "! ", "? "} {
		if i := strings.LastIndex(body, sep); i > cut {
			cut = i + len(sep) - 1
		}
	}
	if cut < 0 {
		return line
	}
	return strings.TrimSpace(line[cut+1:])
}

// FirstLine is the first non-empty line of a message, without markdown markers.
func FirstLine(text string) string {
	for _, line := range strings.Split(text, "\n") {
		if l := cleanLine(line); l != "" {
			return l
		}
	}
	return ""
}

var leadingMarkers = regexp.MustCompile(`^(#+\s*|[-*]\s+|\d+\.\s+|>\s*)`)

func cleanLine(line string) string {
	l := strings.TrimSpace(line)
	l = leadingMarkers.ReplaceAllString(l, "")
	l = strings.ReplaceAll(l, "**", "")
	l = strings.ReplaceAll(l, "`", "")
	return strings.TrimSpace(l)
}
