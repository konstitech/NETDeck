package infra_test

import (
	"bytes"
	"context"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"syscall"
	"testing"
	"time"
)

type versionRepo struct {
	t *testing.T
	dir string
}

func newVersionRepo(t *testing.T) *versionRepo {
	t.Helper()
	r := &versionRepo{t: t, dir: t.TempDir()}
	r.git("init", "-q", "--object-format=sha1")
	r.git("config", "user.name", "CI Fixture")
	r.git("config", "user.email", "fixture@example.invalid")
	return r
}

func (r *versionRepo) git(args ...string) string {
	r.t.Helper()
	cmd := exec.Command("git", args...)
	cmd.Dir = r.dir
	cmd.Env = []string{"PATH=" + os.Getenv("PATH"), "HOME=" + r.dir, "LC_ALL=C", "GIT_CONFIG_NOSYSTEM=1", "GIT_CONFIG_GLOBAL=/dev/null", "GIT_AUTHOR_DATE=2000-01-01T00:00:00Z", "GIT_COMMITTER_DATE=2000-01-01T00:00:00Z"}
	out, err := cmd.CombinedOutput()
	if err != nil {
		r.t.Fatalf("git %q: %v: %s", args, err, out)
	}
	return strings.TrimSpace(string(out))
}

func (r *versionRepo) commit(message string) string {
	r.t.Helper()
	r.git("commit", "-q", "--allow-empty", "--cleanup=verbatim", "-m", message)
	return r.git("rev-parse", "HEAD")
}

type versionResult struct {
	stdout string
	stderr string
	code int
}

type versionRequest struct { event, branch, ref, sha string }
type versionFailure struct { code int; reason string }
type handoffRequest struct { identity versionRequest; want string }

func (r *versionRepo) resolve(request versionRequest, args []string) versionResult {
	r.t.Helper()
	argv := append([]string{filepath.Join(root(r.t), "ci/woodpecker/version.sh")}, args...)
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second); defer cancel()
	cmd := exec.CommandContext(ctx, "bash", argv...)
	cmd.Dir = r.dir
	cmd.Env = []string{"PATH=" + os.Getenv("PATH"), "HOME=" + r.dir, "LC_ALL=C", "CI_PIPELINE_EVENT=" + request.event, "CI_COMMIT_BRANCH=" + request.branch, "CI_COMMIT_REF=" + request.ref, "CI_COMMIT_SHA=" + request.sha}
	var stdout, stderr bytes.Buffer
	cmd.Stdout, cmd.Stderr = &stdout, &stderr
	err := cmd.Run()
	if ctx.Err() != nil { r.t.Fatal("resolver exceeded test deadline") }
	code := 0
	if err != nil {
		if exit, ok := err.(*exec.ExitError); ok {
			code = exit.ExitCode()
		} else {
			r.t.Fatalf("run resolver: %v", err)
		}
	}
	return versionResult{stdout.String(), stderr.String(), code}
}

func (r *versionRepo) main() versionResult {
	return r.resolve(versionRequest{"push", "main", "refs/heads/main", r.git("rev-parse", "HEAD")}, nil)
}

func (r *versionRepo) pr() versionResult {
	return r.resolve(versionRequest{"pull_request", "main", "refs/pull/1/head", r.git("rev-parse", "HEAD")}, nil)
}

func assertVersion(t *testing.T, got versionResult, value string) {
	t.Helper()
	want := versionResult{value + "\n", "netdeck_version result=ok reason=none\n", 0}
	if got != want {
		t.Errorf("resolver = %+v, want %+v", got, want)
	}
}

func assertVersionFailure(t *testing.T, got versionResult, failure versionFailure) {
	t.Helper()
	want := versionResult{"", fmt.Sprintf("netdeck_version result=failed reason=%s\n", failure.reason), failure.code}
	if got != want {
		t.Errorf("resolver = %+v, want %+v", got, want)
	}
}

func TestWoodpeckerVersionHistory(t *testing.T) {
	for _, tool := range []string{"git", "bash"} {
		if _, err := exec.LookPath(tool); err != nil {
			t.Fatalf("required tool %s: %v", tool, err)
		}
	}
	t.Run("bumps", func(t *testing.T) {
		for _, tc := range []struct{ message, want string }{
			{"+semver: major", "3.0.0"}, {"+semver: minor", "2.5.0"},
			{"+semver: patch", "2.4.8"}, {"ordinary change", "2.4.8"},
		} {
			t.Run(tc.message, func(t *testing.T) {
				r := newVersionRepo(t)
				r.commit("anchor")
				r.git("tag", "v2.4.7")
				r.commit(tc.message)
				assertVersion(t, r.main(), tc.want)
			})
		}
		r := newVersionRepo(t)
		r.commit("root")
		assertVersion(t, r.main(), "0.0.1")
	})
	t.Run("pr_counts", func(t *testing.T) {
		r := newVersionRepo(t)
		r.commit("first")
		assertVersion(t, r.pr(), "0.0.0-1")
		r.commit("second")
		assertVersion(t, r.pr(), "0.0.0-2")
		r.git("tag", "v2.4.7")
		assertVersion(t, r.pr(), "2.4.7-0")
		assertVersion(t, r.main(), "2.4.8")
		r.git("tag", "0.0.0")
		r.git("tag", "-d", "v2.4.7")
		assertVersion(t, r.pr(), "0.0.0-0")
		r.git("tag", "-d", "0.0.0")
		r.git("tag", "v2.4.7")
		r.git("checkout", "-q", "-b", "side")
		r.commit("+semver: major")
		r.git("checkout", "-q", "-")
		r.commit("other")
		r.git("merge", "-q", "--no-ff", "side", "-m", "merge")
		assertVersion(t, r.pr(), "2.4.7-3")
	})
	t.Run("event_identity", func(t *testing.T) {
		r := newVersionRepo(t)
		old := r.commit("first")
		sha := r.commit("second")
		for _, tc := range []versionRequest{
			{"push", "feature", "refs/heads/feature", sha},
			{"push", "main", "refs/heads/feature", sha},
			{"tag", "main", "refs/tags/v1.0.0", sha},
			{"pull_request_closed", "main", "refs/pull/1/head", sha},
			{"pull_request", "main", "refs/pull/1/merge", sha},
			{"pull_request", "", "refs/pull/1/head", sha},
			{"push", "main", "refs/heads/main", ""},
			{"push", "main", "refs/heads/main", strings.Repeat("0", 40)},
			{"push", "main", "refs/heads/main", "bad"},
			{"push", "main", "refs/heads/main", old},
		} {
			assertVersionFailure(t, r.resolve(tc, nil), versionFailure{2, "identity"})
		}
		assertVersionFailure(t, r.resolve(versionRequest{"push", "main", "refs/heads/main", sha}, []string{"unexpected"}), versionFailure{2, "usage"})
		assertVersion(t, r.resolve(versionRequest{"pull_request", "feature", "refs/pull/1/head", sha}, nil), "0.0.0-2")
	})
	t.Run("messages", func(t *testing.T) {
		r := newVersionRepo(t)
		r.commit("+semver: major")
		r.git("tag", "v2.4.7")
		marker := filepath.Join(r.dir, "payload")
		r.commit(" +semver: major\n+semver: MAJOR\n+semver: minor \n$(touch " + marker + ")")
		assertVersion(t, r.main(), "2.4.8")
		if _, err := os.Stat(marker); !os.IsNotExist(err) { t.Fatalf("payload executed: %v", err) }
		r.git("checkout", "-q", "-b", "side")
		r.commit("subject\n\n+semver: minor\r\n")
		r.git("checkout", "-q", "-")
		r.commit("+semver: patch\n+semver: patch")
		r.git("merge", "-q", "--no-ff", "side", "-m", "merge")
		assertVersion(t, r.main(), "2.5.0")
		tree := r.git("rev-parse", "HEAD^{tree}")
		parent := r.git("rev-parse", "HEAD")
		raw := fmt.Sprintf("tree %s\nparent %s\nauthor Fixture <fixture@example.invalid> 946684800 +0000\ncommitter Fixture <fixture@example.invalid> 946684800 +0000\n\n+semver: major", tree, parent)
		cmd := exec.Command("git", "hash-object", "-t", "commit", "-w", "--stdin")
		cmd.Dir, cmd.Stdin = r.dir, strings.NewReader(raw)
		out, err := cmd.CombinedOutput(); if err != nil { t.Fatalf("raw commit: %v %s", err, out) }
		r.git("reset", "-q", "--hard", strings.TrimSpace(string(out)))
		assertVersion(t, r.main(), "3.0.0")
	})
	t.Run("tag_snapshot", func(t *testing.T) {
		r := newVersionRepo(t)
		r.commit("root")
		r.git("checkout", "-q", "-b", "side")
		r.commit("side")
		r.git("tag", "-a", "inner", "-m", "inner")
		r.git("tag", "-a", "v2.10.0", "inner", "-m", "outer")
		r.git("tag", "2.10.0")
		r.git("checkout", "-q", "-")
		r.commit("main")
		r.git("tag", "2.9.9")
		r.git("merge", "-q", "--no-ff", "side", "-m", "merge")
		r.git("checkout", "-q", "--detach", "HEAD^")
		r.commit("unreachable")
		r.git("tag", "9.0.0")
		r.git("checkout", "-q", "-")
		r.git("tag", "v03.0.0")
		r.git("tag", "v99.0.0-rc")
		r.git("tag", "v99.0.0+build")
		blob := exec.Command("git", "hash-object", "-w", "--stdin")
		blob.Dir, blob.Stdin = r.dir, strings.NewReader("blob")
		out, err := blob.CombinedOutput(); if err != nil { t.Fatal(err) }
		r.git("tag", "v50.0.0", strings.TrimSpace(string(out)))
		assertVersion(t, r.main(), "2.10.1")
		r.git("tag", "-f", "2.10.0", "HEAD")
		assertVersionFailure(t, r.main(), versionFailure{1, "tag_conflict"})
		r.git("tag", "-d", "2.10.0")
		r.git("tag", "v1.0.0", "HEAD")
		r.git("tag", "1.0.0", "HEAD^")
		assertVersion(t, r.main(), "2.10.1")
	})
	t.Run("component_limit", func(t *testing.T) {
		r := newVersionRepo(t); r.commit("root"); r.git("tag", "65534.2.3"); r.commit("+semver: major")
		assertVersionFailure(t, r.main(), versionFailure{1, "version_range"})
		r.git("reset", "-q", "--hard", "HEAD^"); r.commit("+semver: patch")
		assertVersion(t, r.main(), "65534.2.4")
		r.git("tag", "v65535.0.0")
		assertVersionFailure(t, r.main(), versionFailure{1, "version_range"})
		r.git("tag", "-d", "v65535.0.0"); r.git("tag", "999999999999999999999999999999.0.0")
		assertVersionFailure(t, r.main(), versionFailure{1, "version_range"})
	})
	t.Run("incomplete_history", func(t *testing.T) {
		r := newVersionRepo(t); sha := r.commit("root")
		r.git("config", "extensions.partialClone", "origin")
		assertVersionFailure(t, r.main(), versionFailure{1, "history"})
		r.git("config", "--unset", "extensions.partialClone")
		r.git("config", "remote.origin.promisor", "true")
		assertVersionFailure(t, r.main(), versionFailure{1, "history"})
		r.git("config", "--unset", "remote.origin.promisor")
		graft := filepath.Join(r.dir, ".git", "info", "grafts")
		if err := os.WriteFile(graft, []byte{}, 0600); err != nil { t.Fatal(err) }
		assertVersionFailure(t, r.main(), versionFailure{1, "history"})
		if err := os.Remove(graft); err != nil { t.Fatal(err) }
		r.commit("next")
		clone := filepath.Join(t.TempDir(), "shallow")
		cmd := exec.Command("git", "clone", "-q", "--depth=1", "file://"+r.dir, clone)
		if out, err := cmd.CombinedOutput(); err != nil { t.Fatalf("clone: %v %s", err, out) }
		shallow := &versionRepo{t:t, dir:clone}
		assertVersionFailure(t, shallow.main(), versionFailure{1, "history"})
		unborn := newVersionRepo(t)
		assertVersionFailure(t, unborn.resolve(versionRequest{"push", "main", "refs/heads/main", sha}, nil), versionFailure{1, "history"})
		nonrepo := &versionRepo{t:t, dir:t.TempDir()}
		assertVersionFailure(t, nonrepo.resolve(versionRequest{"push", "main", "refs/heads/main", sha}, nil), versionFailure{1, "history"})
		replaced := newVersionRepo(t)
		original := replaced.commit("ordinary")
		replaced.git("checkout", "-q", "--orphan", "replacement")
		replacement := replaced.commit("+semver: major")
		replaced.git("checkout", "-q", "--detach", original)
		replaced.git("replace", original, replacement)
		assertVersion(t, replaced.main(), "0.0.1")
		missing := newVersionRepo(t)
		ancestor := missing.commit("ancestor")
		missing.commit("child")
		missing.git("tag", "v2.4.7")
		if err := os.Remove(filepath.Join(missing.dir, ".git", "objects", ancestor[:2], ancestor[2:])); err != nil { t.Fatal(err) }
		assertVersionFailure(t, missing.main(), versionFailure{1, "history"})
		broken := newVersionRepo(t); broken.commit("root")
		ref := filepath.Join(broken.dir, ".git", "refs", "tags", "v1.0.0")
		if err := os.WriteFile(ref, []byte(strings.Repeat("a", 40)+"\n"), 0600); err != nil { t.Fatal(err) }
		assertVersionFailure(t, broken.main(), versionFailure{1, "history"})
	})
	t.Run("read_only_replay", func(t *testing.T) {
		r := newVersionRepo(t); r.commit("root"); r.git("tag", "v2.4.7"); r.commit("next")
		r.git("checkout", "-q", "--detach")
		before := r.git("show-ref", "--head")
		sha := r.git("rev-parse", "HEAD")
		results := make(chan versionResult, 2)
		for i := 0; i < 2; i++ {
			go func() { results <- r.resolve(versionRequest{"push", "main", "refs/heads/main", sha}, nil) }()
		}
		for i := 0; i < 2; i++ { assertVersion(t, <-results, "2.4.8") }
		assertVersion(t, r.main(), "2.4.8"); assertVersion(t, r.main(), "2.4.8")
		if after := r.git("show-ref", "--head"); before != after { t.Fatal("refs changed") }
		if status := r.git("status", "--porcelain"); status != "" { t.Fatalf("workspace changed: %s", status) }
	})
	t.Run("git_failure", func(t *testing.T) {
		r := newVersionRepo(t); r.commit("root")
		for _, mode := range []string{"fail", "warning"} {
			got := r.fault(t, mode)
			assertVersionFailure(t, got, versionFailure{1, "history"})
		}
		assertVersion(t, r.main(), "0.0.1")
	})
	t.Run("git_deadline", func(t *testing.T) {
		r := newVersionRepo(t); r.commit("root")
		assertVersionFailure(t, r.fault(t, "deadline"), versionFailure{1, "timeout"})
	})
	t.Run("git_canceled", func(t *testing.T) {
		r := newVersionRepo(t); r.commit("root")
		assertVersionFailure(t, r.fault(t, "canceled"), versionFailure{1, "canceled"})
	})
	t.Run("corrupt_git_output", func(t *testing.T) {
		for _, mode := range []string{"corrupt", "truncated", "delimiter"} {
			r := newVersionRepo(t); r.commit("root")
			assertVersionFailure(t, r.fault(t, mode), versionFailure{1, "history"})
		}
	})
	t.Run("malformed_listings", func(t *testing.T) {
		r := newVersionRepo(t)
		a := r.commit("anchor")
		r.git("tag", "v2.4.7")
		b := r.commit("next")
		for _, listing := range []struct{ name, args, data string }{
			{"refs", "for-each-ref --format=%(refname)%09%(objectname) refs/tags/", "refs/tags/v2.4.7\t" + a + "\n"},
			{"ancestry", "rev-list " + b + " --", b + "\n" + a + "\n"},
			{"range", "rev-list " + b + " ^" + a + " --", b + "\n"},
		} {
			for _, tail := range []string{"unterminated", "junk"} {
				t.Run(listing.name+"/"+tail, func(t *testing.T) {
					data := listing.data + "junk"
					if tail == "unterminated" { data = strings.TrimSuffix(listing.data, "\n") }
					r.inject(t, listing.args, []byte(data))
					assertVersionFailure(t, r.main(), versionFailure{1, "history"})
				})
			}
		}
	})
	t.Run("malformed_peel", func(t *testing.T) {
		r := newVersionRepo(t)
		a := r.commit("anchor")
		r.git("tag", "v2.4.7")
		good := a + " commit\n"
		for name, data := range map[string]string{
			"extra_field": a+" commit extra\n", "blank": good+"\n", "empty": "",
			"extra_reply": good+good, "unterminated": strings.TrimSuffix(good, "\n"),
			"nul": a+" com\x00mit\n", "junk": good+"junk",
		} {
			t.Run(name, func(t *testing.T) {
				r.inject(t, "cat-file --batch-check=%(objectname) %(objecttype)", []byte(data))
				assertVersionFailure(t, r.main(), versionFailure{1, "history"})
			})
		}
	})
	t.Run("batch_after_major", func(t *testing.T) {
		r := newVersionRepo(t)
		r.commit("anchor")
		r.git("tag", "v2.4.7")
		b := r.commit("ordinary")
		c := r.commit("+semver: major")
		frame := func(id string) []byte {
			cmd := exec.Command("git", "cat-file", "--batch")
			cmd.Dir, cmd.Stdin = r.dir, strings.NewReader(id+"\n")
			out, err := cmd.Output(); if err != nil { t.Fatal(err) }; return out
		}
		first, second := frame(c), frame(b)
		assertVersion(t, r.main(), "3.0.0")
		identity := versionRequest{"push", "main", "refs/heads/main", c}
		r.handoff(t, handoffRequest{identity, "3.0.0"})
		for name, data := range map[string][]byte{
			"truncated": append(append([]byte{}, first...), second[:len(second)-2]...),
			"trailing_junk": append(append(append([]byte{}, first...), second...), []byte("junk")...),
		} {
			t.Run(name, func(t *testing.T) {
				r.inject(t, "cat-file --batch", data)
				assertVersionFailure(t, r.main(), versionFailure{1, "history"})
				r.handoff(t, handoffRequest{identity, ""})
			})
		}
	})
	t.Run("message_bytes", func(t *testing.T) {
		r := newVersionRepo(t)
		r.commit("anchor")
		r.git("tag", "v2.4.7")
		parent := r.git("rev-parse", "HEAD")
		tree := r.git("rev-parse", "HEAD^{tree}")
		for _, tc := range []struct{ body, want string }{
			{"+semver: ma\x00jor\n"+strings.Repeat("+semver: major", 300)+"\n+semver: minor\r\n", "2.5.0"},
			{"+semver: major\r", "2.4.8"},
		} {
			raw := fmt.Sprintf("tree %s\nparent %s\nauthor Fixture <fixture@example.invalid> 946684800 +0000\ncommitter Fixture <fixture@example.invalid> 946684800 +0000\n\n%s", tree, parent, tc.body)
			cmd := exec.Command("git", "hash-object", "--literally", "-t", "commit", "-w", "--stdin")
			cmd.Dir, cmd.Stdin = r.dir, strings.NewReader(raw)
			out, err := cmd.Output(); if err != nil { t.Fatal(err) }
			r.git("reset", "-q", "--hard", strings.TrimSpace(string(out)))
			assertVersion(t, r.main(), tc.want)
		}
	})
	t.Run("scratch_write_failure", func(t *testing.T) {
		r := newVersionRepo(t)
		sha := r.commit("root")
		r.git("tag", "v2.4.7")
		git, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
		dir := t.TempDir()
		proxy := fmt.Sprintf("#!/bin/bash\nif [[ $1 == for-each-ref ]]; then scratch=$(dirname \"$(readlink /proc/self/fd/2)\"); ln -s /dev/full \"$scratch/requests\" || exit 1; fi\nexec %q \"$@\"\n", git)
		if err := os.WriteFile(filepath.Join(dir, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
		t.Setenv("PATH", dir+":"+os.Getenv("PATH"))
		assertVersionFailure(t, r.main(), versionFailure{1, "history"})
		r.handoff(t, handoffRequest{versionRequest{"push", "main", "refs/heads/main", sha}, ""})
	})
	t.Run("output_failure", func(t *testing.T) {
		r := newVersionRepo(t); r.commit("root")
		assertVersionFailure(t, r.fault(t, "output-error"), versionFailure{1, "output"})
	})
	t.Run("consumer_handoff", func(t *testing.T) {
		r := newVersionRepo(t); r.commit("root")
		r.handoff(t, handoffRequest{versionRequest{"pull_request", "main", "refs/pull/1/head", r.git("rev-parse", "HEAD")}, "0.0.0-1"})
		r.git("tag", "v2.4.7"); r.commit("+semver: minor")
		r.handoff(t, handoffRequest{versionRequest{"push", "main", "refs/heads/main", r.git("rev-parse", "HEAD")}, "2.5.0"})
		r.handoff(t, handoffRequest{versionRequest{"push", "main", "refs/heads/main", strings.Repeat("a", 40)}, ""})
		clone := filepath.Join(t.TempDir(), "shallow")
		cmd := exec.Command("git", "clone", "-q", "--depth=1", "file://"+r.dir, clone)
		if out, err := cmd.CombinedOutput(); err != nil { t.Fatalf("clone: %v %s", err, out) }
		shallow := &versionRepo{t:t, dir:clone}
		shallow.handoff(t, handoffRequest{versionRequest{"push", "main", "refs/heads/main", shallow.git("rev-parse", "HEAD")}, ""})
		dir := t.TempDir()
		log, receipt := filepath.Join(dir, "git-called"), filepath.Join(dir, "receipt")
		proxy := fmt.Sprintf("#!/bin/sh\nprintf called > %q\nexit 1\n", log)
		if err := os.WriteFile(filepath.Join(dir, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
		ctx, cancel := context.WithTimeout(context.Background(), 5*time.Second); defer cancel()
		snapshot := exec.CommandContext(ctx, "sh", "-c", `snapshot() { return 1; }; snapshot || exit "$?"; version=$(bash "$RESOLVER") || exit "$?"; printf '%s' "$version" > "$RECEIPT"`)
		snapshot.Dir = r.dir
		snapshot.Env = []string{"PATH="+dir+":"+os.Getenv("PATH"), "RESOLVER="+filepath.Join(root(t), "ci/woodpecker/version.sh"), "RECEIPT="+receipt}
		if err := snapshot.Run(); err == nil || ctx.Err() != nil { t.Fatalf("snapshot failure: %v", err) }
		for _, path := range []string{log, receipt} { if _, err := os.Stat(path); !os.IsNotExist(err) { t.Fatalf("unexpected snapshot side effect %s: %v", path, err) } }
	})
}

func (r *versionRepo) inject(t *testing.T, args string, data []byte) {
	t.Helper()
	git, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
	dir := t.TempDir()
	payload := filepath.Join(dir, "payload")
	if err := os.WriteFile(payload, data, 0600); err != nil { t.Fatal(err) }
	proxy := fmt.Sprintf("#!/bin/bash\nif [[ \"$*\" == %q ]]; then cat %q; exit 0; fi\nexec %q \"$@\"\n", args, payload, git)
	if err := os.WriteFile(filepath.Join(dir, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
	t.Setenv("PATH", dir+":"+os.Getenv("PATH"))
}

func (r *versionRepo) fault(t *testing.T, mode string) versionResult {
	t.Helper()
	git, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
	timeout, err := exec.LookPath("timeout"); if err != nil { t.Fatal(err) }
	dir := t.TempDir()
	ready := filepath.Join(dir, "ready")
	scratch := filepath.Join(dir, "scratch")
	if err := os.Mkdir(scratch, 0700); err != nil { t.Fatal(err) }
	proxy := fmt.Sprintf(`#!/bin/bash
mode=%q
if [[ $mode == fail ]]; then echo 'secret sentinel' >&2; exit 1; fi
if [[ $mode == warning ]]; then echo 'secret sentinel' >&2; exec %q "$@"; fi
if [[ $1 == cat-file && $2 == --batch ]]; then
 case $mode in
 deadline|canceled) echo $$ > %q; exec sleep 60;;
 corrupt) read -r id; printf '%%s commit nope\n' "$id"; exit 0;;
 truncated) read -r id; printf '%%s commit 10\n123456789' "$id"; exit 0;;
 delimiter) read -r id; printf '%%s commit 1\nx' "$id"; exit 0;;
 esac
fi
exec %q "$@"
`, mode, git, ready, git)
	if err := os.WriteFile(filepath.Join(dir, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
	if mode == "deadline" {
		wrapper := fmt.Sprintf("#!/bin/bash\n[[ $1 == --signal=TERM && $2 == --kill-after=1s && $3 == 120s ]] || exit 99\nshift 3\nexec %q --signal=TERM --kill-after=1s 2s \"$@\"\n", timeout)
		if err := os.WriteFile(filepath.Join(dir, "timeout"), []byte(wrapper), 0700); err != nil { t.Fatal(err) }
	}
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second); defer cancel()
	cmd := exec.CommandContext(ctx, "bash", filepath.Join(root(t), "ci/woodpecker/version.sh"))
	cmd.WaitDelay = 250 * time.Millisecond
	cmd.Dir = r.dir
	cmd.Env = []string{"PATH="+dir+":"+os.Getenv("PATH"), "TMPDIR="+scratch, "CI_PIPELINE_EVENT=push", "CI_COMMIT_BRANCH=main", "CI_COMMIT_REF=refs/heads/main", "CI_COMMIT_SHA="+r.git("rev-parse", "HEAD")}
	var stdout, stderr bytes.Buffer
	if mode == "output-error" {
		full, err := os.OpenFile("/dev/full", os.O_WRONLY, 0); if err != nil { t.Fatal(err) }; defer full.Close()
		cmd.Stdout = full
	} else { cmd.Stdout = &stdout }
	cmd.Stderr = &stderr
	if err := cmd.Start(); err != nil { t.Fatal(err) }
	if mode == "canceled" {
		for {
			if _, err := os.Stat(ready); err == nil { break }
			if ctx.Err() != nil { t.Fatal("proxy did not become ready") }
			time.Sleep(10*time.Millisecond)
		}
		if err := cmd.Process.Signal(syscall.SIGTERM); err != nil { t.Fatal(err) }
	}
	err = cmd.Wait()
	if entries, err := os.ReadDir(scratch); err != nil || len(entries) != 0 { t.Errorf("scratch not cleaned: %v %v", entries, err) }
	if data, readErr := os.ReadFile(ready); readErr == nil {
		if pid, parseErr := strconv.Atoi(strings.TrimSpace(string(data))); parseErr == nil && pid > 1 {
			if syscall.Kill(pid, 0) == nil { _ = syscall.Kill(pid, syscall.SIGKILL); t.Error("Git proxy survived resolver") }
		}
	}
	if ctx.Err() != nil { t.Fatalf("fault timed out: %s", mode) }
	code := 0
	if err != nil { if e, ok := err.(*exec.ExitError); ok { code = e.ExitCode() } else { t.Fatal(err) } }
	return versionResult{stdout.String(), stderr.String(), code}
}

func (r *versionRepo) handoff(t *testing.T, request handoffRequest) {
	t.Helper()
	helper, err := os.ReadFile(filepath.Join(root(t), "ci/woodpecker/version.sh")); if err != nil { t.Fatal(err) }
	path := filepath.Join(r.dir, "ci", "woodpecker")
	if err := os.MkdirAll(path, 0700); err != nil { t.Fatal(err) }
	if err := os.WriteFile(filepath.Join(path, "version.sh"), helper, 0600); err != nil { t.Fatal(err) }
	dir := t.TempDir()
	receipt := filepath.Join(dir, "receipt")
	log := filepath.Join(dir, "commands")
	git, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
	proxy := fmt.Sprintf(`#!/bin/bash
[[ ! ${SECRET_SENTINEL+x} && ! ${GIT_CONFIG_COUNT+x} && ! ${GIT_OBJECT_DIRECTORY+x} && ! ${HOME+x} ]] || exit 2
case $1 in rev-parse|config|rev-list|for-each-ref|cat-file) ;; *) exit 3;; esac
printf '%%s\n' "$*" >> %q
exec %q "$@"
`, log, git)
	if err := os.WriteFile(filepath.Join(dir, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
	identity, want := request.identity, request.want
	ctx, cancel := context.WithTimeout(context.Background(), 15*time.Second); defer cancel()
	cmd := exec.CommandContext(ctx, "sh", "-c", `version=$(bash ./ci/woodpecker/version.sh) || exit "$?"; build() { printf '%s' "$1" > "$RECEIPT"; }; build "$version"`)
	cmd.Dir = r.dir
	cmd.Env = []string{"PATH="+dir+":"+os.Getenv("PATH"), "CI_PIPELINE_EVENT="+identity.event, "CI_COMMIT_BRANCH="+identity.branch, "CI_COMMIT_REF="+identity.ref, "CI_COMMIT_SHA="+identity.sha, "RECEIPT="+receipt, "SECRET_SENTINEL=synthetic-secret", "GIT_CONFIG_COUNT=1", "GIT_CONFIG_KEY_0=core.bare", "GIT_CONFIG_VALUE_0=true", "GIT_OBJECT_DIRECTORY=/nonexistent"}
	out, runErr := cmd.CombinedOutput()
	if ctx.Err() != nil { t.Fatal("handoff exceeded test deadline") }
	if want == "" {
		if runErr == nil { t.Fatalf("invalid history reached consumer: %s", out) }
		reason, code := "history", 1
		if identity.sha != r.git("rev-parse", "HEAD") { reason, code = "identity", 2 }
		if exit, ok := runErr.(*exec.ExitError); !ok || exit.ExitCode() != code { t.Fatalf("unexpected handoff error: %v", runErr) }
		if string(out) != "netdeck_version result=failed reason="+reason+"\n" { t.Fatalf("unexpected failure event: %q", out) }
		if _, err := os.Stat(receipt); !os.IsNotExist(err) { t.Fatalf("unexpected receipt: %v", err) }
	} else {
		if runErr != nil { t.Fatalf("handoff: %v %s", runErr, out) }
		got, err := os.ReadFile(receipt); if err != nil || string(got) != want { t.Fatalf("receipt = %q, %v; want %q", got, err, want) }
	}
	if data, err := os.ReadFile(log); err != nil || len(data) == 0 { t.Fatalf("missing Git audit: %v", err) }
}
