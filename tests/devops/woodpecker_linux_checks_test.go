package infra_test

import (
	"bufio"
	"bytes"
	"context"
	"encoding/json"
	"crypto/sha256"
	"fmt"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"syscall"
	"testing"
	"time"
)

// TestWoodpeckerWorkflowSelection evaluates the actual root event predicates.
// It intentionally supports only the configured simple alternatives: an
// unfamiliar shape must be reviewed rather than silently treated as eligible.
func TestWoodpeckerWorkflowSelection(t *testing.T) {
	workflow := readProject(t, ".woodpecker/linux.yaml")
	lines := strings.Split(workflow, "\n")
	if len(lines) == 0 || lines[0] != "when:" {
		t.Fatal("workflow has no root when alternatives")
	}
	type predicate struct{ event, branch string }
	var predicates []predicate
	for _, line := range lines[1:] {
		if line == "" {
			continue
		}
		if !strings.HasPrefix(line, " ") {
			break
		}
		switch {
		case strings.HasPrefix(line, "  - event: "):
			value := strings.TrimPrefix(line, "  - event: ")
			if value == "" || strings.ContainsAny(value, " []{}#\t") {
				t.Fatalf("unsupported event predicate %q", line)
			}
			predicates = append(predicates, predicate{event: value})
		case strings.HasPrefix(line, "    branch: ") && len(predicates) > 0 && predicates[len(predicates)-1].branch == "":
			value := strings.TrimPrefix(line, "    branch: ")
			if value == "" || strings.ContainsAny(value, " []{}#\t") {
				t.Fatalf("unsupported branch predicate %q", line)
			}
			predicates[len(predicates)-1].branch = value
		default:
			t.Fatalf("unsupported when structure %q", line)
		}
	}
	if len(predicates) != 2 {
		t.Fatalf("got %d event alternatives, want 2", len(predicates))
	}
	for _, tc := range []struct {
		name, event, branch string
		want                bool
	}{
		{"pr_main", "pull_request", "main", true},
		{"pr_other", "pull_request", "feature", true},
		{"main_direct", "push", "main", true},
		{"main_merge", "push", "main", true},
		{"other_push", "push", "feature", false},
		{"tag", "tag", "", false},
		{"closed_pr", "pull_request_closed", "main", false},
		{"cron", "cron", "main", false},
		{"manual", "manual", "main", false},
	} {
		t.Run(tc.name, func(t *testing.T) {
			selected := false
			for _, p := range predicates {
				selected = selected || (p.event == tc.event && (p.branch == "" || p.branch == tc.branch))
			}
			if selected != tc.want {
				t.Errorf("event %q branch %q: selected=%v, want %v", tc.event, tc.branch, selected, tc.want)
			}
		})
	}
}

func TestWoodpeckerPlatformDelegates(t *testing.T) {
	for _, tc := range []struct {
		name, workflow, delegate string
		commands                 []string
	}{
		{"macos", ".woodpecker/macos.yaml", "devops/woodpecker/native-aot-macos.sh", []string{
			"      - /bin/bash devops/woodpecker/native-aot-macos.sh",
		}},
		{"windows", ".woodpecker/windows.yaml", "devops/woodpecker/native-aot-windows.ps1", []string{
			"      - '& ./devops/woodpecker/native-aot-windows.ps1 -Mode Build; exit $LASTEXITCODE'",
			"      - '& ./devops/woodpecker/native-aot-windows.ps1 -Mode Verify; exit $LASTEXITCODE'",
		}},
	} {
		t.Run(tc.name, func(t *testing.T) {
			workflow := readProject(t, tc.workflow)
			for _, command := range tc.commands {
				if !strings.Contains("\n"+workflow+"\n", "\n"+command+"\n") {
					t.Errorf("missing configured delegate command %q", command)
				}
			}
			info, err := os.Stat(filepath.Join(root(t), tc.delegate))
			if err != nil {
				t.Fatal(err)
			}
			if !info.Mode().IsRegular() {
				t.Fatalf("delegate %q is not a regular file", tc.delegate)
			}
		})
	}
}

// These cases invoke the actual producer in disposable repositories and stop
// before any network request; they also protect tracked user changes.
func TestWoodpeckerLinuxChecks(t *testing.T) {
	t.Run("identity_and_history", func(t *testing.T) {
		for _, tc := range []struct{ name, key, value, phase string; code int }{
			{"missing_repo", "CI_REPO", "", "identity", 2},
			{"missing_pipeline", "CI_PIPELINE_NUMBER", "", "identity", 2},
			{"missing_event", "CI_PIPELINE_EVENT", "", "identity", 2},
			{"missing_branch", "CI_COMMIT_BRANCH", "", "identity", 2},
			{"missing_ref", "CI_COMMIT_REF", "", "identity", 2},
			{"missing_sha", "CI_COMMIT_SHA", "", "identity", 2},
			{"wrong_repo", "CI_REPO", "other/repo", "identity", 2},
			{"noncanonical_pipeline", "CI_PIPELINE_NUMBER", "042", "identity", 2},
			{"zero_sha", "CI_COMMIT_SHA", strings.Repeat("0", 40), "identity", 2},
			{"uppercase_sha", "CI_COMMIT_SHA", strings.Repeat("A", 40), "identity", 2},
			{"wrong_branch", "CI_COMMIT_BRANCH", "feature", "identity", 2},
			{"wrong_ref", "CI_COMMIT_REF", "refs/heads/feature", "identity", 2},
			{"control_ref", "CI_COMMIT_REF", "refs/heads/main\nbad", "identity", 2},
			{"pr_merge_ref", "PR_MERGE", "", "identity", 2},
			{"old_sha", "OLD_SHA", "", "identity", 2},
			{"extra_argument", "ARG", "", "identity", 2},
			{"shallow", "SHALLOW", "", "history", 1},
			{"partial", "PARTIAL", "", "history", 1},
			{"promisor", "PROMISOR", "", "history", 1},
			{"graft", "GRAFT", "", "history", 1},
			{"alternate", "ALTERNATE", "", "history", 1},
			{"missing_ancestor", "MISSING", "", "history", 1},
		} {
			t.Run(tc.name, func(t *testing.T) {
				r := newVersionRepo(t)
				old := r.commit("initial")
				sha := r.commit("second")
				env := map[string]string{"CI_REPO": "konstitech/NETDeck", "CI_PIPELINE_NUMBER": "42", "CI_PIPELINE_EVENT": "push", "CI_COMMIT_BRANCH": "main", "CI_COMMIT_REF": "refs/heads/main", "CI_COMMIT_SHA": sha}
				switch tc.key {
				case "PR_MERGE": env["CI_PIPELINE_EVENT"], env["CI_COMMIT_REF"] = "pull_request", "refs/pull/9/merge"
				case "OLD_SHA": env["CI_COMMIT_SHA"] = old
				case "SHALLOW": if err := os.WriteFile(filepath.Join(r.dir, ".git/shallow"), []byte(sha+"\n"), 0600); err != nil { t.Fatal(err) }
				case "PARTIAL": r.git("config", "extensions.partialClone", "origin")
				case "PROMISOR": r.git("config", "remote.origin.promisor", "true")
				case "GRAFT": if err := os.WriteFile(filepath.Join(r.dir, ".git/info/grafts"), []byte(sha+"\n"), 0600); err != nil { t.Fatal(err) }
				case "ALTERNATE": if err := os.WriteFile(filepath.Join(r.dir, ".git/objects/info/alternates"), []byte("/nonexistent\n"), 0600); err != nil { t.Fatal(err) }
				case "MISSING": if err := os.Remove(filepath.Join(r.dir, ".git/objects", old[:2], old[2:])); err != nil { t.Fatal(err) }
				case "ARG":
				default: env[tc.key] = tc.value
				}
				bin := t.TempDir()
				realGit, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
				proxy := "#!/bin/sh\ncase \"$*\" in *ls-remote*|*fetch*|*push*) touch "+strconv.Quote(filepath.Join(bin, "remote"))+"; exit 91;; esac\nexec "+strconv.Quote(realGit)+" \"$@\"\n"
				if err := os.WriteFile(filepath.Join(bin, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
				args := []string{filepath.Join(root(t), "ci/woodpecker/linux-checks.sh")}
				if tc.key == "ARG" { args = append(args, "extra") }
				cmd := exec.Command("bash", args...)
				cmd.Dir = r.dir
				cmd.Env = []string{"PATH="+bin+":"+os.Getenv("PATH")}
				for key, value := range env { cmd.Env = append(cmd.Env, key+"="+value) }
				out, err := cmd.CombinedOutput()
				exit, ok := err.(*exec.ExitError)
				want := "netdeck_linux_checks result=failed phase="+tc.phase+" reason=invalid\n"
				if !ok || exit.ExitCode() != tc.code || string(out) != want { t.Fatalf("got %q, %v; want %q", out, err, want) }
				if _, err := os.Stat(filepath.Join(bin, "remote")); !os.IsNotExist(err) { t.Fatalf("unexpected remote operation: %v", err) }
				if _, err := os.Lstat(filepath.Join(r.dir, "artifacts/linux-x64")); !os.IsNotExist(err) { t.Fatalf("unexpected handoff: %v", err) }
			})
		}
	})
	t.Run("pre_promotion_checkout_race", func(t *testing.T) {
		for _, mode := range []string{"head", "staged", "unstaged"} {
			t.Run(mode, func(t *testing.T) { runChecksFinalBarrier(t, mode) })
		}
	})
	t.Run("receipt_creation", func(t *testing.T) { runChecksFinalBarrier(t, "receipt") })
	t.Run("snapshot_races", func(t *testing.T) {
		for _, mode := range []string{"add", "delete", "move", "reannotate", "fetch_mismatch", "reorder", "post_advertisement", "local_cache", "replay"} {
			t.Run(mode, func(t *testing.T) { runChecksSnapshotRace(t, mode) })
		}
	})
	t.Run("version_boundaries", func(t *testing.T) {
		for _, mode := range []string{"tag_head", "alias_same", "alias_conflict", "component_limit", "component_invalid", "component_overflow"} {
			t.Run(mode, func(t *testing.T) { runChecksSnapshotRace(t, mode) })
		}
	})
	t.Run("resolver_output", func(t *testing.T) {
		for _, mode := range []string{"resolver_two_lines", "resolver_unterminated", "resolver_wrong_mode", "resolver_nonzero"} {
			t.Run(mode, func(t *testing.T) { runChecksSnapshotRace(t, mode) })
		}
	})
	t.Run("pr_and_main", func(t *testing.T) {
		for _, tc := range []struct{ event, branch, ref, version string }{
			{"pull_request", "feature", "refs/pull/9/head", "2.4.7-1"},
			{"push", "main", "refs/heads/main", "2.5.0"},
		} {
			t.Run(tc.event, func(t *testing.T) {
				r := newVersionRepo(t)
				r.commit("anchor")
				r.git("tag", "-a", "v2.4.7", "-m", "annotated release")
				sha := r.commit("+semver: minor")
				r.git("checkout", "--detach", sha)
				for _, name := range []string{"ci/woodpecker/version.sh", ".github/scripts/linux-artifact.sh"} {
					data, err := os.ReadFile(filepath.Join(root(t), name)); if err != nil { t.Fatal(err) }
					path := filepath.Join(r.dir, name)
					if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil { t.Fatal(err) }
					if err := os.WriteFile(path, data, 0700); err != nil { t.Fatal(err) }
				}
				bin := t.TempDir()
				compiler, err := exec.LookPath("clang")
				if err != nil { compiler, err = exec.LookPath("cc") }
				if err != nil { t.Fatal("native fixture requires clang or cc") }
				source := filepath.Join(bin, "fixture.c")
				if err := os.WriteFile(source, []byte("#include <stdio.h>\nint main(void) { fputs(\"NDK001: This initialization build does not accept arguments.\\n\", stderr); return 2; }\n"), 0600); err != nil { t.Fatal(err) }
				for _, args := range [][]string{{source, "-o", filepath.Join(bin, "app")}, {"-shared", "-fPIC", source, "-o", filepath.Join(bin, "libonigwrap.so")}} {
					if out, err := exec.Command(compiler, args...).CombinedOutput(); err != nil { t.Fatalf("compiling fixture: %v: %s", err, out) }
				}
				pkg := filepath.Join(bin, "packages", "onigwrap", "1.0.0")
				native := filepath.Join(pkg, "runtimes/linux-x64/native")
				if err := os.MkdirAll(native, 0700); err != nil { t.Fatal(err) }
				lib, err := os.ReadFile(filepath.Join(bin, "libonigwrap.so")); if err != nil { t.Fatal(err) }
				if err := os.WriteFile(filepath.Join(native, "libonigwrap.so"), lib, 0600); err != nil { t.Fatal(err) }
				if err := os.WriteFile(filepath.Join(pkg, "THIRD-PARTY-NOTICES.TXT"), []byte("notice\n"), 0600); err != nil { t.Fatal(err) }
				assets := filepath.Join(r.dir, "src/konstitech.DotNetDeck.Tui/obj/project.assets.json")
				if err := os.MkdirAll(filepath.Dir(assets), 0700); err != nil { t.Fatal(err) }
				data, err := json.Marshal(map[string]any{"libraries": map[string]any{"Onigwrap/1.0.0": map[string]string{"path": "onigwrap/1.0.0"}}, "packageFolders": map[string]any{filepath.Join(bin, "packages") + "/": map[string]any{}}}); if err != nil { t.Fatal(err) }
				if err := os.WriteFile(assets, data, 0600); err != nil { t.Fatal(err) }
				realGit, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
				// Rewrite only the fixed public authority; file transport is enabled solely in this fixture.
				gitProxy := "#!/bin/bash\nargs=()\nnetwork=0\nfor arg in \"$@\"; do\n  case \"$arg\" in ls-remote|fetch) network=1;; push|tag|receive-pack|send-pack) echo \"$*\" >> " + strconv.Quote(filepath.Join(bin, "publication")) + "; exit 91;; https://github.com/konstitech/NETDeck.git) arg=" + strconv.Quote(r.dir) + ";; esac\n  args+=(\"$arg\")\ndone\ncase \" $* \" in *' update-ref '*' refs/tags/'*) echo \"$*\" >> " + strconv.Quote(filepath.Join(bin, "publication")) + "; exit 91;; esac\nif (( network )); then export GIT_ALLOW_PROTOCOL=file; fi\nexec " + realGit + " \"${args[@]}\"\n"
				dotnet := "#!/bin/sh\nprintf '%s\\n' \"$*\" >> " + filepath.Join(bin, "calls") + "\n[ ! -f " + filepath.Join(bin, "fail-") + "\"$1\" ] || exit 1\nif [ \"$1\" = publish ]; then\nwhile [ \"$1\" != -o ]; do shift; done\nshift\nmkdir -p \"$1\"\ncp " + filepath.Join(bin, "app") + " \"$1/dotnet-deck\"\ncp " + filepath.Join(bin, "libonigwrap.so") + " \"$1/libonigwrap.so\"\nfi\n"
				goDouble := "#!/bin/sh\n[ ! -f " + filepath.Join(bin, "fail-go") + " ]\n"
				docker := "#!/bin/sh\necho \"$*\" >> " + strconv.Quote(filepath.Join(bin, "publication")) + "\nexit 91\n"
				for name, content := range map[string]string{"git": gitProxy, "go": goDouble, "dotnet": dotnet, "docker": docker} {
					if err := os.WriteFile(filepath.Join(bin, name), []byte(content), 0700); err != nil { t.Fatal(err) }
				}
				if !strings.Contains(readProject(t, ".woodpecker/linux.yaml"), "bash ./ci/woodpecker/linux-checks.sh") { t.Fatal("workflow does not select producer") }
				producer, err := os.ReadFile(filepath.Join(root(t), "ci/woodpecker/linux-checks.sh")); if err != nil { t.Fatal(err) }
				if err := os.WriteFile(filepath.Join(r.dir, "ci/woodpecker/linux-checks.sh"), producer, 0700); err != nil { t.Fatal(err) }
				cmd := exec.Command("bash", "./ci/woodpecker/linux-checks.sh")
				cmd.Dir = r.dir
				cmd.Env = []string{"PATH=" + bin + ":" + os.Getenv("PATH"), "CI_REPO=konstitech/NETDeck", "CI_PIPELINE_NUMBER=42", "CI_PIPELINE_EVENT=" + tc.event, "CI_COMMIT_BRANCH=" + tc.branch, "CI_COMMIT_REF=" + tc.ref, "CI_COMMIT_SHA=" + sha}
				refsBefore := r.git("show-ref")
				if out, err := cmd.CombinedOutput(); err != nil { t.Fatalf("producer: %v: %s", err, out) }
				if got := r.git("show-ref"); got != refsBefore { t.Fatalf("checkout refs changed: %q != %q", got, refsBefore) }
				if _, err := os.Stat(filepath.Join(bin, "publication")); !os.IsNotExist(err) { t.Fatalf("publication attempted: %v", err) }
				calls, err := os.ReadFile(filepath.Join(bin, "calls")); if err != nil { t.Fatal(err) }
				lines := strings.Split(strings.TrimSpace(string(calls)), "\n")
				if len(lines) != 4 { t.Fatalf("dotnet calls: %q", calls) }
				for i, line := range lines {
					fields := strings.Fields(line)
					wantCommand := []string{"restore", "build", "run", "publish"}[i]
					if len(fields) == 0 || fields[0] != wantCommand { t.Fatalf("unexpected operation: %q", line) }
					prefix := "-p:"; if wantCommand == "run" { prefix = "--property:" }
					for _, property := range []string{"Version="+tc.version, "InformationalVersion="+tc.version, "IncludeSourceRevisionInInformationalVersion=false"} {
						found := false
						for _, field := range fields { if field == "--" { break }; if field == prefix+property { found = true } }
						if !found { t.Errorf("missing %s before separator: %s", property, line) }
					}
					if wantCommand == "run" && !strings.Contains(line, "-- --treenode-filter /*/konstitech.DotNetDeck.Foundation.Tests/*/*") { t.Errorf("missing Foundation filter: %s", line) }
				}
				metadata := checksHandoffMetadata{"konstitech/NETDeck", tc.event, tc.branch, tc.ref, sha, "42", true}
				accepted := probeChecksHandoff(r.dir, metadata)
				if accepted != (tc.event == "push") { t.Fatalf("consumer accepted=%v for %s", accepted, tc.event) }
				if tc.event == "pull_request" {
					if _, err := os.Lstat(filepath.Join(r.dir, "artifacts/linux-x64/verified-release.txt")); !os.IsNotExist(err) { t.Fatalf("PR receipt exists: %v", err) }
				}
				if accepted {
					receiptPath := filepath.Join(r.dir, "artifacts/linux-x64/verified-release.txt")
					receipt, err := os.ReadFile(receiptPath); if err != nil { t.Fatal(err) }
					digests := make([]string, 0, 3)
					for _, name := range []string{"dotnet-deck", "libonigwrap.so", "onigwrap.NOTICES.txt"} {
						content, err := os.ReadFile(filepath.Join(r.dir, "artifacts/linux-x64", name)); if err != nil { t.Fatal(err) }
						digests = append(digests, fmt.Sprintf("%x", sha256.Sum256(content)))
					}
					wantReceipt := fmt.Sprintf("schema=1\npipeline=42\ncommit=%s\nversion=2.5.0\nrid=linux-x64\ndotnet-deck.sha256=%s\nlibonigwrap.so.sha256=%s\nonigwrap.NOTICES.txt.sha256=%s\n", sha, digests[0], digests[1], digests[2])
					if string(receipt) != wantReceipt { t.Fatalf("receipt = %q, want %q", receipt, wantReceipt) }
					if err := os.Remove(receiptPath); err != nil { t.Fatal(err) }
					if probeChecksHandoff(r.dir, metadata) { t.Fatal("missing receipt accepted") }
					receiptTarget := filepath.Join(bin, "receipt-target")
					if err := os.WriteFile(receiptTarget, receipt, 0600); err != nil { t.Fatal(err) }
					if err := os.Symlink(receiptTarget, receiptPath); err != nil { t.Fatal(err) }
					if probeChecksHandoff(r.dir, metadata) { t.Fatal("symlinked receipt accepted") }
					if err := os.Remove(receiptPath); err != nil { t.Fatal(err) }
					if err := os.WriteFile(receiptPath, receipt, 0600); err != nil { t.Fatal(err) }
					for _, bad := range []string{
						strings.TrimSuffix(string(receipt), "\n"), string(receipt)+"schema=1\n",
						strings.Replace(string(receipt), "schema=1\n", "schema=2\n", 1),
						strings.Replace(string(receipt), "pipeline=42\n", "pipeline=43\n", 1),
						strings.Replace(string(receipt), "commit="+sha+"\n", "commit="+strings.Repeat("a", 40)+"\n", 1),
						strings.Replace(string(receipt), "rid=linux-x64\n", "rid=linux-arm64\n", 1),
						strings.Replace(string(receipt), "version=2.5.0\n", "version=2.5.0-1\n", 1),
					} {
						if err := os.WriteFile(receiptPath, []byte(bad), 0600); err != nil { t.Fatal(err) }
						if probeChecksHandoff(r.dir, metadata) { t.Fatal("malformed producer receipt accepted") }
					}
					if err := os.WriteFile(receiptPath, receipt, 0600); err != nil { t.Fatal(err) }
					for _, name := range []string{"dotnet-deck", "libonigwrap.so", "onigwrap.NOTICES.txt"} {
						path := filepath.Join(r.dir, "artifacts/linux-x64", name)
						original, err := os.ReadFile(path); if err != nil { t.Fatal(err) }
						if err := os.WriteFile(path, append(original, 1), 0600); err != nil { t.Fatal(err) }
						if probeChecksHandoff(r.dir, metadata) { t.Fatalf("tampered %s accepted", name) }
						if err := os.WriteFile(path, original, 0600); err != nil { t.Fatal(err) }
						if err := os.Remove(path); err != nil { t.Fatal(err) }
						if probeChecksHandoff(r.dir, metadata) { t.Fatalf("missing %s accepted", name) }
						target := filepath.Join(bin, "symlink-target")
						if err := os.WriteFile(target, original, 0600); err != nil { t.Fatal(err) }
						if err := os.Symlink(target, path); err != nil { t.Fatal(err) }
						if probeChecksHandoff(r.dir, metadata) { t.Fatalf("symlinked %s accepted", name) }
						if err := os.Remove(path); err != nil { t.Fatal(err) }
						if err := os.WriteFile(path, original, 0700); err != nil { t.Fatal(err) }
					}
					for _, bad := range []checksHandoffMetadata{
						{"other/repo", "push", "main", "refs/heads/main", sha, "42", true},
						{"konstitech/NETDeck", "pull_request", "main", "refs/pull/9/head", sha, "42", true},
						{"konstitech/NETDeck", "push", "feature", "refs/heads/main", sha, "42", true},
						{"konstitech/NETDeck", "push", "main", "refs/heads/feature", sha, "42", true},
						{"konstitech/NETDeck", "push", "main", "refs/heads/main", sha, "43", true},
						{"konstitech/NETDeck", "push", "main", "refs/heads/main", sha, "42", false},
					} { if probeChecksHandoff(r.dir, bad) { t.Fatal("invalid scheduler metadata accepted") } }
					t.Run("replay_refuses_existing_handoff", func(t *testing.T) {
						run := exec.Command("bash", "./ci/woodpecker/linux-checks.sh")
						run.Dir, run.Env = cmd.Dir, cmd.Env
						output, err := run.CombinedOutput()
						exit, ok := err.(*exec.ExitError)
						if !ok || exit.ExitCode() != 1 || string(output) != "netdeck_linux_checks result=failed phase=handoff reason=failed\n" { t.Fatalf("replay: %q, %v", output, err) }
						got, err := os.ReadFile(receiptPath)
						if err != nil || string(got) != string(receipt) || !probeChecksHandoff(r.dir, metadata) { t.Fatalf("existing handoff changed: %v", err) }
					})
					if err := os.RemoveAll(filepath.Join(r.dir, "artifacts/linux-x64")); err != nil { t.Fatal(err) }
					for _, failure := range []struct{ command, phase string; calls int }{
						{"go", "go_tests", 0}, {"restore", "restore", 1}, {"build", "build", 2},
						{"run", "foundation_tests", 3}, {"publish", "publish", 4},
					} {
						t.Run("downstream_failure_"+failure.command, func(t *testing.T) {
							marker := filepath.Join(bin, "fail-"+failure.command)
							if err := os.WriteFile(marker, nil, 0600); err != nil { t.Fatal(err) }
							defer os.Remove(marker)
							if err := os.WriteFile(filepath.Join(bin, "calls"), nil, 0600); err != nil { t.Fatal(err) }
							run := exec.Command("bash", "./ci/woodpecker/linux-checks.sh")
							run.Dir, run.Env = cmd.Dir, cmd.Env
							output, err := run.CombinedOutput()
							exit, ok := err.(*exec.ExitError)
							want := "netdeck_linux_checks result=failed phase="+failure.phase+" reason=failed\n"
							if !ok || exit.ExitCode() != 1 || string(output) != want { t.Fatalf("got %q, %v; want %q", output, err, want) }
							log, err := os.ReadFile(filepath.Join(bin, "calls")); if err != nil { t.Fatal(err) }
							if got := strings.Count(string(log), "\n"); got != failure.calls { t.Fatalf("dotnet calls=%d, want %d: %s", got, failure.calls, log) }
							if _, err := os.Lstat(filepath.Join(r.dir, "artifacts/linux-x64")); !os.IsNotExist(err) { t.Fatalf("unexpected handoff: %v", err) }
							if _, err := os.Stat(filepath.Join(bin, "publication")); !os.IsNotExist(err) { t.Fatalf("publication attempted after failure: %v", err) }
						})
					}
					for _, fault := range []struct{ name, mutation string }{
						{"missing_library", `rm "$1/libonigwrap.so"`},
						{"bad_library_magic", `printf bad > "$1/libonigwrap.so"`},
						{"symlink_library", `mv "$1/libonigwrap.so" "$1/real-lib"; ln -s real-lib "$1/libonigwrap.so"`},
						{"nonexecutable_binary", `chmod -x "$1/dotnet-deck"`},
						{"symlink_binary", `mv "$1/dotnet-deck" "$1/real-app"; ln -s real-app "$1/dotnet-deck"`},
						{"bad_smoke", `printf '#!/bin/sh\nexit 0\n' > "$1/dotnet-deck"; chmod +x "$1/dotnet-deck"`},
						{"bad_library_class", `printf '\001' | dd of="$1/libonigwrap.so" bs=1 seek=4 conv=notrunc status=none`},
						{"bad_library_machine", `printf '\267\000' | dd of="$1/libonigwrap.so" bs=1 seek=18 conv=notrunc status=none`},
						{"missing_notice", `rm `+strconv.Quote(filepath.Join(pkg, "THIRD-PARTY-NOTICES.TXT"))},
						{"wrong_smoke_diagnostic", `printf '#!/bin/sh\nprintf "wrong diagnostic\\n" >&2\nexit 2\n' > "$1/dotnet-deck"; chmod +x "$1/dotnet-deck"`},
					} {
						t.Run("artifact_"+fault.name, func(t *testing.T) {
							injected := strings.Replace(dotnet, "\nfi\n", "\n"+fault.mutation+"\nfi\n", 1)
							if err := os.WriteFile(filepath.Join(bin, "dotnet"), []byte(injected), 0700); err != nil { t.Fatal(err) }
							defer os.WriteFile(filepath.Join(bin, "dotnet"), []byte(dotnet), 0700)
							defer os.WriteFile(filepath.Join(pkg, "THIRD-PARTY-NOTICES.TXT"), []byte("notice\n"), 0600)
							run := exec.Command("bash", "./ci/woodpecker/linux-checks.sh")
							run.Dir, run.Env = cmd.Dir, cmd.Env
							output, err := run.CombinedOutput()
							exit, ok := err.(*exec.ExitError)
							if !ok || exit.ExitCode() != 1 || !strings.HasSuffix(string(output), "netdeck_linux_checks result=failed phase=artifact reason=invalid\n") { t.Fatalf("got %q, %v", output, err) }
							if _, err := os.Lstat(filepath.Join(r.dir, "artifacts/linux-x64")); !os.IsNotExist(err) { t.Fatalf("unexpected handoff: %v", err) }
							if _, err := os.Stat(filepath.Join(bin, "publication")); !os.IsNotExist(err) { t.Fatalf("publication attempted after artifact failure: %v", err) }
						})
					}
					for _, fault := range []string{"checksum", "rename", "stale_symlink"} {
						t.Run("handoff_"+fault, func(t *testing.T) {
							final := filepath.Join(r.dir, "artifacts/linux-x64")
							if fault == "stale_symlink" {
								if err := os.Symlink(filepath.Join(bin, "absent-target"), final); err != nil { t.Fatal(err) }
								defer os.Remove(final)
							} else {
								command := "sha256sum"
								if fault == "rename" { command = "mv" }
								real, err := exec.LookPath(command); if err != nil { t.Fatal(err) }
								script := "#!/bin/sh\n"
								if fault == "checksum" {
									script += "case \"$1\" in */publish/dotnet-deck) exit 1;; esac\n"
								} else {
									script += "case \"$*\" in *'--no-clobber'*) exit 1;; esac\n"
								}
								script += "exec "+strconv.Quote(real)+" \"$@\"\n"
								path := filepath.Join(bin, command)
								if err := os.WriteFile(path, []byte(script), 0700); err != nil { t.Fatal(err) }
								defer os.Remove(path)
							}
							run := exec.Command("bash", "./ci/woodpecker/linux-checks.sh")
							run.Dir, run.Env = cmd.Dir, cmd.Env
							output, err := run.CombinedOutput()
							exit, ok := err.(*exec.ExitError)
							if !ok || exit.ExitCode() != 1 || !strings.HasSuffix(string(output), "netdeck_linux_checks result=failed phase=handoff reason=failed\n") { t.Fatalf("got %q, %v", output, err) }
							info, err := os.Lstat(final)
							if fault == "stale_symlink" {
								if err != nil || info.Mode()&os.ModeSymlink == 0 { t.Fatalf("stale symlink replaced: %v", err) }
							} else if !os.IsNotExist(err) { t.Fatalf("unexpected handoff: %v", err) }
							if _, err := os.Stat(filepath.Join(bin, "publication")); !os.IsNotExist(err) { t.Fatalf("publication attempted: %v", err) }
						})
					}
				}
			})
		}
	})
	t.Run("sdk_properties", func(t *testing.T) {
		for _, tc := range []struct{ version, numeric string }{
			{"2.4.7-1", "2.4.7.0"},
			{"2.5.0", "2.5.0.0"},
		} {
			t.Run(tc.version, func(t *testing.T) {
				cmd := exec.Command("dotnet", "msbuild", "src/konstitech.DotNetDeck.Tui/konstitech.DotNetDeck.Tui.csproj",
					"-nologo", "-target:GetAssemblyVersion", "-getProperty:Version,AssemblyVersion,FileVersion,InformationalVersion",
					"-p:Version="+tc.version, "-p:InformationalVersion="+tc.version,
					"-p:IncludeSourceRevisionInInformationalVersion=false")
				cmd.Dir = root(t)
				out, err := cmd.CombinedOutput()
				if err != nil { t.Fatalf("SDK property evaluation: %v: %s", err, out) }
				var result struct { Properties map[string]string }
				if err := json.Unmarshal(out, &result); err != nil { t.Fatalf("SDK output: %v: %s", err, out) }
				for key, want := range map[string]string{"Version": tc.version, "InformationalVersion": tc.version, "AssemblyVersion": tc.numeric, "FileVersion": tc.numeric} {
					if got := result.Properties[key]; got != want { t.Errorf("%s = %q, want %q", key, got, want) }
				}
				if os.Getenv("NETDECK_TEST_REAL_SDK") != "1" { return }
				dir := t.TempDir()
				files := map[string]string{
					"probe.csproj": `<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>`,
					"NuGet.Config": `<configuration><packageSources><clear /></packageSources></configuration>`,
					"Program.cs": `using System; using System.Reflection; var a = Assembly.GetExecutingAssembly(); Console.WriteLine(a.GetName().Version); Console.WriteLine(a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion);`,
				}
				for name, content := range files {
					if err := os.WriteFile(filepath.Join(dir, name), []byte(content), 0600); err != nil { t.Fatal(err) }
				}
				run := func(args ...string) string {
					t.Helper()
					cmd := exec.Command("dotnet", args...)
					cmd.Dir = dir
					out, err := cmd.CombinedOutput()
					if err != nil { t.Fatalf("dotnet %v: %v: %s", args, err, out) }
					return string(out)
				}
				run("restore", "probe.csproj", "--configfile", "NuGet.Config", "-p:Version="+tc.version, "-p:InformationalVersion="+tc.version, "-p:IncludeSourceRevisionInInformationalVersion=false", "-p:SourceRevisionId=deadbeef")
				run("build", "probe.csproj", "--no-restore", "-p:Version="+tc.version, "-p:InformationalVersion="+tc.version, "-p:IncludeSourceRevisionInInformationalVersion=false", "-p:SourceRevisionId=deadbeef")
				got := run("run", "--project", "probe.csproj", "--no-restore", "--no-build", "--property:Version="+tc.version, "--property:InformationalVersion="+tc.version, "--property:IncludeSourceRevisionInInformationalVersion=false", "--property:SourceRevisionId=deadbeef", "--")
				if got != tc.numeric+"\n"+tc.version+"\n" { t.Fatalf("running assembly metadata: %q", got) }
			})
		}
	})
	t.Run("snapshot_protocol", func(t *testing.T) {
		for _, seam := range []string{"before", "after", "local"} {
			for _, fault := range []string{"duplicate_equal", "duplicate_different", "truncated", "nul", "extra_field", "peeled"} {
				t.Run(seam+"/"+fault, func(t *testing.T) { runChecksSnapshotProtocol(t, seam, fault) })
			}
		}
		for _, seam := range []string{"before", "after", "fetch"} {
			for _, fault := range []string{"failure", "warning"} {
				t.Run(seam+"/"+fault, func(t *testing.T) { runChecksSnapshotProtocol(t, seam, fault) })
			}
		}
		t.Run("missing_tag_object", func(t *testing.T) { runChecksSnapshotProtocol(t, "peel", "missing") })
	})
	t.Run("sanitized_lifecycle", func(t *testing.T) {
		for _, mode := range []string{"included_promisor", "git_warning", "timeout", "stubborn_timeout", "canceled", "snapshot_canceled", "snapshot_timeout", "deadline_cumulative"} {
			t.Run(mode, func(t *testing.T) {
				r := newVersionRepo(t)
				sha := r.commit("initial")
				bin := t.TempDir()
				scratch := t.TempDir()
				realGit, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
				if mode == "included_promisor" {
					config := filepath.Join(bin, "included-config")
					if err := os.WriteFile(config, []byte("[remote \"origin\"]\n promisor = true\n"), 0600); err != nil { t.Fatal(err) }
					r.git("config", "--local", "include.path", config)
				}
				marker := filepath.Join(bin, "child")
				action := ""
				switch mode {
				case "git_warning":
					action = `case "$*" in *--show-toplevel*) echo secret-sentinel >&2; exit 0;; esac`
				case "timeout", "canceled":
					action = `case "$*" in *--show-toplevel*) echo $$ > `+strconv.Quote(marker)+`; exec sleep 30;; esac`
				case "stubborn_timeout":
					action = `case "$*" in *--show-toplevel*) trap '' TERM; echo $$ > `+strconv.Quote(marker)+`; exec sleep 30;; esac`
				case "snapshot_canceled", "snapshot_timeout":
					action = `case "$*" in *ls-remote*) echo $$ > `+strconv.Quote(marker)+`; exec sleep 30;; esac`
				case "deadline_cumulative":
					action = `case "$*" in *--show-toplevel*|*--verify*) sleep 1.3;; esac`
				}
				proxy := "#!/bin/sh\n"+action+"\ncase \"$*\" in *ls-remote*|*fetch*|*push*) exit 91;; esac\nexec "+strconv.Quote(realGit)+" \"$@\"\n"
				if err := os.WriteFile(filepath.Join(bin, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
				if mode == "timeout" || mode == "stubborn_timeout" || mode == "deadline_cumulative" {
					realTimeout, err := exec.LookPath("timeout"); if err != nil { t.Fatal(err) }
					wrapper := "#!/bin/bash\n[ \"$1\" = -k ] && [ \"$2\" = 1 ] && [ \"$3\" = 120 ] || exit 99\nshift 3\nexec "+strconv.Quote(realTimeout)+" -k 1 2 \"$@\"\n"
					if err := os.WriteFile(filepath.Join(bin, "timeout"), []byte(wrapper), 0700); err != nil { t.Fatal(err) }
				}
				if mode == "snapshot_timeout" {
					realTimeout, err := exec.LookPath("timeout"); if err != nil { t.Fatal(err) }
					wrapper := "#!/bin/bash\nif [ \"$1\" = --foreground ]; then [ \"$2\" = -k ] && [ \"$3\" = 1 ] && [ \"$4\" = 60 ] || exit 99; shift 4; exec "+strconv.Quote(realTimeout)+" --foreground -k 1 2 \"$@\"; fi\nexec "+strconv.Quote(realTimeout)+" \"$@\"\n"
					if err := os.WriteFile(filepath.Join(bin, "timeout"), []byte(wrapper), 0700); err != nil { t.Fatal(err) }
				}
				ctx, cancel := context.WithTimeout(context.Background(), 12*time.Second); defer cancel()
				cmd := exec.CommandContext(ctx, "bash", filepath.Join(root(t), "ci/woodpecker/linux-checks.sh"))
				cmd.Dir = r.dir
				cmd.Env = []string{"PATH="+bin+":"+os.Getenv("PATH"), "TMPDIR="+scratch, "CI_REPO=konstitech/NETDeck", "CI_PIPELINE_NUMBER=42", "CI_PIPELINE_EVENT=push", "CI_COMMIT_BRANCH=main", "CI_COMMIT_REF=refs/heads/main", "CI_COMMIT_SHA="+sha, "GIT_TRACE=secret-sentinel"}
				var output bytes.Buffer
				cmd.Stdout, cmd.Stderr = &output, &output
				if err := cmd.Start(); err != nil { t.Fatal(err) }
				if mode == "canceled" || mode == "snapshot_canceled" {
					for {
						if _, err := os.Stat(marker); err == nil { break }
						if ctx.Err() != nil { t.Fatal("Git child did not reach barrier") }
						time.Sleep(10*time.Millisecond)
					}
					if err := cmd.Process.Signal(syscall.SIGTERM); err != nil { t.Fatal(err) }
				}
				err = cmd.Wait()
				if ctx.Err() != nil { t.Fatal("producer did not terminate") }
				exit, ok := err.(*exec.ExitError)
				reason, phase := "invalid", "history"
				if mode == "timeout" || mode == "stubborn_timeout" || mode == "snapshot_timeout" || mode == "deadline_cumulative" { reason = "timeout" }
				if mode == "canceled" || mode == "snapshot_canceled" { reason = "canceled" }
				if mode == "snapshot_canceled" || mode == "snapshot_timeout" { phase = "snapshot" }
				want := "netdeck_linux_checks result=failed phase="+phase+" reason="+reason+"\n"
				if !ok || exit.ExitCode() != 1 || output.String() != want { t.Fatalf("got %q, %v; want %q", output.String(), err, want) }
				if mode == "timeout" || mode == "stubborn_timeout" || mode == "canceled" || mode == "snapshot_canceled" || mode == "snapshot_timeout" {
					data, err := os.ReadFile(marker); if err != nil { t.Fatal(err) }
					pid, err := strconv.Atoi(strings.TrimSpace(string(data))); if err != nil { t.Fatal(err) }
					if err := syscall.Kill(pid, 0); err == nil { t.Fatalf("Git child %d still exists", pid) }
				}
				entries, err := os.ReadDir(scratch); if err != nil || len(entries) != 0 { t.Fatalf("scratch not cleaned: %v %v", entries, err) }
			})
		}
	})
	for _, mode := range []string{"staged", "unstaged"} {
		t.Run("pre_invocation_dirty/"+mode, func(t *testing.T) {
			r := newVersionRepo(t)
			path := filepath.Join(r.dir, "tracked.txt")
			if err := os.WriteFile(path, []byte("original\n"), 0600); err != nil { t.Fatal(err) }
			r.git("add", "tracked.txt")
			sha := r.commit("initial")
			if err := os.WriteFile(path, []byte("edited\n"), 0600); err != nil { t.Fatal(err) }
			if mode == "staged" { r.git("add", "tracked.txt") }
			before := r.git("status", "--porcelain=v1", "--untracked-files=no")
			cmd := exec.Command("bash", filepath.Join(root(t), "ci/woodpecker/linux-checks.sh"))
			cmd.Dir = r.dir
			cmd.Env = []string{"PATH=" + os.Getenv("PATH"), "CI_REPO=konstitech/NETDeck", "CI_PIPELINE_NUMBER=42", "CI_PIPELINE_EVENT=push", "CI_COMMIT_BRANCH=main", "CI_COMMIT_REF=refs/heads/main", "CI_COMMIT_SHA=" + sha}
			output, err := cmd.CombinedOutput()
			exit, ok := err.(*exec.ExitError)
			if !ok || exit.ExitCode() != 1 || string(output) != "netdeck_linux_checks result=failed phase=history reason=invalid\n" {
				t.Fatalf("got %q, %v", output, err)
			}
			if got := r.git("status", "--porcelain=v1", "--untracked-files=no"); got != before { t.Fatalf("tracked state changed: %q != %q", got, before) }
			if got, err := os.ReadFile(path); err != nil || string(got) != "edited\n" { t.Fatalf("worktree changed: %q, %v", got, err) }
			if _, err := os.Lstat(filepath.Join(r.dir, "artifacts", "linux-x64")); !os.IsNotExist(err) { t.Fatalf("unexpected handoff: %v", err) }
		})
	}
	t.Run("empty_snapshot_stops_on_go_failure", func(t *testing.T) {
		r := newVersionRepo(t)
		sha := r.commit("initial")
		resolver, err := os.ReadFile(filepath.Join(root(t), "ci/woodpecker/version.sh"))
		if err != nil { t.Fatal(err) }
		resolverDir := filepath.Join(r.dir, "ci", "woodpecker")
		if err := os.MkdirAll(resolverDir, 0700); err != nil { t.Fatal(err) }
		if err := os.WriteFile(filepath.Join(resolverDir, "version.sh"), resolver, 0700); err != nil { t.Fatal(err) }
		bin := t.TempDir()
		realGit, err := exec.LookPath("git")
		if err != nil { t.Fatal(err) }
		proxy := "#!/bin/sh\ncase \"$*\" in *ls-remote*) exit 0;; *fetch*|*push*) exit 91;; esac\nexec " + realGit + " \"$@\"\n"
		if err := os.WriteFile(filepath.Join(bin, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
		if err := os.WriteFile(filepath.Join(bin, "go"), []byte("#!/bin/sh\nexit 1\n"), 0700); err != nil { t.Fatal(err) }
		cmd := exec.Command("bash", filepath.Join(root(t), "ci/woodpecker/linux-checks.sh"))
		cmd.Dir = r.dir
		cmd.Env = []string{"PATH=" + bin + ":" + os.Getenv("PATH"), "CI_REPO=konstitech/NETDeck", "CI_PIPELINE_NUMBER=42", "CI_PIPELINE_EVENT=pull_request", "CI_COMMIT_BRANCH=feature", "CI_COMMIT_REF=refs/pull/9/head", "CI_COMMIT_SHA=" + sha}
		output, err := cmd.CombinedOutput()
		exit, ok := err.(*exec.ExitError)
		if !ok || exit.ExitCode() != 1 || string(output) != "netdeck_linux_checks result=failed phase=go_tests reason=failed\n" {
			t.Fatalf("got %q, %v", output, err)
		}
		if _, err := os.Lstat(filepath.Join(r.dir, "artifacts", "linux-x64")); !os.IsNotExist(err) { t.Fatalf("unexpected handoff: %v", err) }
	})
	t.Run("consumer_receipt_rejection", func(t *testing.T) {
		r := newVersionRepo(t)
		sha := r.commit("initial")
		dir := filepath.Join(r.dir, "artifacts", "linux-x64")
		if err := os.MkdirAll(dir, 0700); err != nil { t.Fatal(err) }
		names := []string{"dotnet-deck", "libonigwrap.so", "onigwrap.NOTICES.txt"}
		digests := make([]string, len(names))
		for i, name := range names {
			data := []byte("fixture-" + name)
			if err := os.WriteFile(filepath.Join(dir, name), data, 0600); err != nil { t.Fatal(err) }
			digests[i] = fmt.Sprintf("%x", sha256.Sum256(data))
		}
		receipt := fmt.Sprintf("schema=1\npipeline=42\ncommit=%s\nversion=2.5.0\nrid=linux-x64\ndotnet-deck.sha256=%s\nlibonigwrap.so.sha256=%s\nonigwrap.NOTICES.txt.sha256=%s\n", sha, digests[0], digests[1], digests[2])
		receiptPath := filepath.Join(dir, "verified-release.txt")
		if err := os.WriteFile(receiptPath, []byte(receipt), 0600); err != nil { t.Fatal(err) }
		metadata := checksHandoffMetadata{"konstitech/NETDeck", "push", "main", "refs/heads/main", sha, "42", true}
		if !probeChecksHandoff(r.dir, metadata) { t.Fatal("valid handoff rejected") }
		badMetadata := metadata; badMetadata.pipeline = "43"
		failed := metadata; failed.producerSucceeded = false
		if probeChecksHandoff(r.dir, badMetadata) || probeChecksHandoff(r.dir, failed) { t.Fatal("invalid scheduler state accepted") }
		for _, bad := range []string{strings.TrimSuffix(receipt, "\n"), receipt + "unknown=x\n", strings.Replace(receipt, "version=2.5.0\n", "version=2.5.0-1\n", 1)} {
			if err := os.WriteFile(receiptPath, []byte(bad), 0600); err != nil { t.Fatal(err) }
			if probeChecksHandoff(r.dir, metadata) { t.Fatal("malformed receipt accepted") }
		}
		if err := os.WriteFile(receiptPath, []byte(receipt), 0600); err != nil { t.Fatal(err) }
		for _, name := range names {
			path := filepath.Join(dir, name)
			original, err := os.ReadFile(path); if err != nil { t.Fatal(err) }
			if err := os.WriteFile(path, []byte("tampered"), 0600); err != nil { t.Fatal(err) }
			if probeChecksHandoff(r.dir, metadata) { t.Fatalf("tampered %s accepted", name) }
			if err := os.WriteFile(path, original, 0600); err != nil { t.Fatal(err) }
		}
	})
}

// probeChecksHandoff is deliberately test-only and cannot publish anything.
type checksHandoffMetadata struct {
	repo, event, branch, ref, sha, pipeline string
	producerSucceeded bool
}

func probeChecksHandoff(workspace string, metadata checksHandoffMetadata) bool {
	sha, pipeline := metadata.sha, metadata.pipeline
	if !metadata.producerSucceeded || metadata.repo != "konstitech/NETDeck" || metadata.event != "push" || metadata.branch != "main" || metadata.ref != "refs/heads/main" || !regexp.MustCompile(`^[1-9][0-9]*$`).MatchString(pipeline) || !regexp.MustCompile(`^[0-9a-f]{40}$`).MatchString(sha) || sha == strings.Repeat("0", 40) { return false }
	cmd := exec.Command("git", "rev-parse", "--verify", "HEAD^{commit}")
	cmd.Dir = workspace
	head, err := cmd.Output()
	if err != nil || string(head) != sha+"\n" { return false }
	dir := filepath.Join(workspace, "artifacts", "linux-x64")
	for _, path := range []string{filepath.Dir(dir), dir} {
		info, err := os.Lstat(path)
		if err != nil || !info.IsDir() || info.Mode()&os.ModeSymlink != 0 { return false }
	}
	readFile := func(name string) ([]byte, bool) {
		path := filepath.Join(dir, name)
		info, err := os.Lstat(path)
		if err != nil || !info.Mode().IsRegular() || info.Mode()&os.ModeSymlink != 0 { return nil, false }
		data, err := os.ReadFile(path)
		return data, err == nil
	}
	data, ok := readFile("verified-release.txt"); if !ok { return false }
	lines := strings.Split(string(data), "\n")
	if len(lines) != 9 || lines[8] != "" || lines[0] != "schema=1" || lines[1] != "pipeline="+pipeline || lines[2] != "commit="+sha || lines[4] != "rid=linux-x64" { return false }
	version := strings.TrimPrefix(lines[3], "version=")
	if lines[3] != "version="+version || !regexp.MustCompile(`^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$`).MatchString(version) { return false }
	for _, part := range strings.Split(version, ".") { n, err := strconv.Atoi(part); if err != nil || n > 65534 { return false } }
	for i, name := range []string{"dotnet-deck", "libonigwrap.so", "onigwrap.NOTICES.txt"} {
		content, ok := readFile(name); if !ok { return false }
		if lines[5+i] != fmt.Sprintf("%s.sha256=%x", name, sha256.Sum256(content)) { return false }
	}
	return true
}

// The proxy blocks before the final real HEAD query, after the three hashes.
func runChecksFinalBarrier(t *testing.T, mode string) {
	t.Helper()
	r := newVersionRepo(t)
	tracked := filepath.Join(r.dir, "tracked.txt")
	if err := os.WriteFile(tracked, []byte("original\n"), 0600); err != nil { t.Fatal(err) }
	r.git("add", "tracked.txt")
	r.commit("anchor")
	r.git("tag", "-a", "v2.4.7", "-m", "annotated")
	sha := r.commit("+semver: minor")
	other := r.commit("same tree")
	r.git("checkout", "--detach", sha)
	for _, name := range []string{"ci/woodpecker/linux-checks.sh", "ci/woodpecker/version.sh", ".github/scripts/linux-artifact.sh"} {
		data, err := os.ReadFile(filepath.Join(root(t), name)); if err != nil { t.Fatal(err) }
		path := filepath.Join(r.dir, name)
		if err := os.MkdirAll(filepath.Dir(path), 0700); err != nil { t.Fatal(err) }
		if err := os.WriteFile(path, data, 0700); err != nil { t.Fatal(err) }
	}
	bin, scratch := t.TempDir(), t.TempDir()
	compiler, err := exec.LookPath("clang"); if err != nil { compiler, err = exec.LookPath("cc") }; if err != nil { t.Fatal(err) }
	source := filepath.Join(bin, "fixture.c")
	if err := os.WriteFile(source, []byte("#include <stdio.h>\nint main(void) { fputs(\"NDK001: This initialization build does not accept arguments.\\n\", stderr); return 2; }\n"), 0600); err != nil { t.Fatal(err) }
	for _, args := range [][]string{{source, "-o", filepath.Join(bin, "app")}, {"-shared", "-fPIC", source, "-o", filepath.Join(bin, "libonigwrap.so")}} {
		if out, err := exec.Command(compiler, args...).CombinedOutput(); err != nil { t.Fatalf("compiler: %v: %s", err, out) }
	}
	pkg := filepath.Join(bin, "packages", "onigwrap", "1.0.0")
	native := filepath.Join(pkg, "runtimes/linux-x64/native")
	if err := os.MkdirAll(native, 0700); err != nil { t.Fatal(err) }
	lib, err := os.ReadFile(filepath.Join(bin, "libonigwrap.so")); if err != nil { t.Fatal(err) }
	if err := os.WriteFile(filepath.Join(native, "libonigwrap.so"), lib, 0600); err != nil { t.Fatal(err) }
	if err := os.WriteFile(filepath.Join(pkg, "THIRD-PARTY-NOTICES.TXT"), []byte("notice\n"), 0600); err != nil { t.Fatal(err) }
	assets := filepath.Join(r.dir, "src/konstitech.DotNetDeck.Tui/obj/project.assets.json")
	if err := os.MkdirAll(filepath.Dir(assets), 0700); err != nil { t.Fatal(err) }
	data, err := json.Marshal(map[string]any{"libraries": map[string]any{"Onigwrap/1.0.0": map[string]string{"path": "onigwrap/1.0.0"}}, "packageFolders": map[string]any{filepath.Join(bin, "packages") + "/": map[string]any{}}}); if err != nil { t.Fatal(err) }
	if err := os.WriteFile(assets, data, 0600); err != nil { t.Fatal(err) }
	ready, proceed := filepath.Join(bin, "ready"), filepath.Join(bin, "proceed")
	for _, path := range []string{ready, proceed} { if err := syscall.Mkfifo(path, 0600); err != nil { t.Fatal(err) } }
	readyPipe, err := os.OpenFile(ready, os.O_RDWR, 0600); if err != nil { t.Fatal(err) }; defer readyPipe.Close()
	proceedPipe, err := os.OpenFile(proceed, os.O_RDWR, 0600); if err != nil { t.Fatal(err) }; defer proceedPipe.Close()
	realGit, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
	realHash, err := exec.LookPath("sha256sum"); if err != nil { t.Fatal(err) }
	realMV, err := exec.LookPath("mv"); if err != nil { t.Fatal(err) }
	hashMarker := filepath.Join(bin, "hashed")
	gitProxy := "#!/bin/bash\nif [[ \"$PWD\" == "+strconv.Quote(r.dir)+" && -f "+strconv.Quote(hashMarker)+" && \"$*\" == 'rev-parse --verify HEAD^{commit}' ]]; then\n printf '%s\\n' \"$PWD\"/artifacts/.linux-checks.*/publish > "+strconv.Quote(ready)+"\n read -r line < "+strconv.Quote(proceed)+"\nfi\nargs=(); network=0\nfor arg in \"$@\"; do case \"$arg\" in ls-remote|fetch) network=1;; push) exit 91;; https://github.com/konstitech/NETDeck.git) arg="+strconv.Quote(r.dir)+";; esac; args+=(\"$arg\"); done\nif (( network )); then export GIT_ALLOW_PROTOCOL=file; fi\nexec "+strconv.Quote(realGit)+" \"${args[@]}\"\n"
	dotnet := "#!/bin/sh\nif [ \"$1\" = publish ]; then while [ \"$1\" != -o ]; do shift; done; shift; mkdir -p \"$1\"; cp "+strconv.Quote(filepath.Join(bin, "app"))+" \"$1/dotnet-deck\"; cp "+strconv.Quote(filepath.Join(bin, "libonigwrap.so"))+" \"$1/libonigwrap.so\"; fi\n"
	hash := "#!/bin/sh\n"+strconv.Quote(realHash)+" \"$@\" || exit $?\ntouch "+strconv.Quote(hashMarker)+"\n"
	mv := "#!/bin/sh\ntouch "+strconv.Quote(filepath.Join(bin, "renamed"))+"\nexec "+strconv.Quote(realMV)+" \"$@\"\n"
	for name, content := range map[string]string{"git": gitProxy, "dotnet": dotnet, "go": "#!/bin/sh\nexit 0\n", "sha256sum": hash, "mv": mv} {
		if err := os.WriteFile(filepath.Join(bin, name), []byte(content), 0700); err != nil { t.Fatal(err) }
	}
	if err := os.MkdirAll(filepath.Join(r.dir, "artifacts"), 0700); err != nil { t.Fatal(err) }
	sentinel := filepath.Join(r.dir, "artifacts", "sentinel")
	if err := os.WriteFile(sentinel, []byte("untouched"), 0600); err != nil { t.Fatal(err) }
	ctx, cancel := context.WithTimeout(context.Background(), 20*time.Second); defer cancel()
	cmd := exec.CommandContext(ctx, "bash", "./ci/woodpecker/linux-checks.sh")
	cmd.Dir = r.dir
	cmd.Env = []string{"PATH="+bin+":"+os.Getenv("PATH"), "TMPDIR="+scratch, "CI_REPO=konstitech/NETDeck", "CI_PIPELINE_NUMBER=42", "CI_PIPELINE_EVENT=push", "CI_COMMIT_BRANCH=main", "CI_COMMIT_REF=refs/heads/main", "CI_COMMIT_SHA="+sha}
	var stdout, stderr bytes.Buffer
	cmd.Stdout, cmd.Stderr = &stdout, &stderr
	if err := cmd.Start(); err != nil { t.Fatal(err) }
	defer func() { if cmd.ProcessState == nil { _ = cmd.Process.Kill(); _ = cmd.Wait() } }()
	barrier := make(chan string, 1)
	go func() { line, _ := bufio.NewReader(readyPipe).ReadString('\n'); barrier <- strings.TrimSpace(line) }()
	var stage string
	select { case stage = <-barrier: case <-ctx.Done(): t.Fatal("final checkout barrier not reached") }
	for _, name := range []string{"dotnet-deck", "libonigwrap.so", "onigwrap.NOTICES.txt"} {
		if info, err := os.Stat(filepath.Join(stage, name)); err != nil || !info.Mode().IsRegular() { t.Fatalf("missing checked payload %s: %v", name, err) }
	}
	if _, err := os.Lstat(filepath.Join(stage, "verified-release.txt")); !os.IsNotExist(err) { t.Fatalf("premature receipt: %v", err) }
	if _, err := os.Lstat(filepath.Join(r.dir, "artifacts/linux-x64")); !os.IsNotExist(err) { t.Fatalf("premature final path: %v", err) }
	switch mode {
	case "head": r.git("checkout", "--detach", other)
	case "staged", "unstaged":
		if err := os.WriteFile(tracked, []byte(mode+" edit\n"), 0600); err != nil { t.Fatal(err) }
		if mode == "staged" { r.git("add", "tracked.txt") }
	case "receipt": if err := os.Mkdir(filepath.Join(stage, "verified-release.txt"), 0700); err != nil { t.Fatal(err) }
	}
	head, status, index := r.git("rev-parse", "HEAD"), r.git("status", "--porcelain=v1", "--untracked-files=no"), r.git("rev-parse", ":tracked.txt")
	switch mode {
	case "head": if head != other || status != "" { t.Fatalf("head mutation not isolated: %s %q", head, status) }
	case "staged": if head != sha || status != "M  tracked.txt" || index == r.git("rev-parse", sha+":tracked.txt") { t.Fatalf("staged mutation not isolated: %s %q", head, status) }
	case "unstaged": if head != sha || status != "M tracked.txt" || index != r.git("rev-parse", sha+":tracked.txt") { t.Fatalf("unstaged mutation not isolated: %s %q", head, status) }
	case "receipt": if head != sha || status != "" { t.Fatalf("receipt mutation changed checkout: %s %q", head, status) }
	}
	worktree, err := os.ReadFile(tracked); if err != nil { t.Fatal(err) }
	if _, err := proceedPipe.WriteString("proceed\n"); err != nil { t.Fatal(err) }
	err = cmd.Wait()
	exit, ok := err.(*exec.ExitError)
	phase, reason, code := "history", "invalid", 1
	if mode == "head" { phase, code = "identity", 2 }; if mode == "receipt" { phase, reason = "handoff", "failed" }
	want := "netdeck_linux_checks result=failed phase="+phase+" reason="+reason+"\n"
	if !ok || exit.ExitCode() != code || stderr.String() != want { t.Fatalf("exit: %v stderr=%q stdout=%q", err, stderr.String(), stdout.String()) }
	if r.git("rev-parse", "HEAD") != head || r.git("status", "--porcelain=v1", "--untracked-files=no") != status || r.git("rev-parse", ":tracked.txt") != index { t.Fatal("checkout state changed after barrier") }
	after, err := os.ReadFile(tracked); if err != nil || !bytes.Equal(worktree, after) { t.Fatal("worktree changed after barrier") }
	for _, path := range []string{stage, filepath.Join(r.dir, "artifacts/linux-x64"), filepath.Join(bin, "renamed")} {
		if _, err := os.Lstat(path); !os.IsNotExist(err) { t.Fatalf("unexpected remaining path %s: %v", path, err) }
	}
	if content, err := os.ReadFile(sentinel); err != nil || string(content) != "untouched" { t.Fatal("unrelated sentinel changed") }
	if entries, err := os.ReadDir(scratch); err != nil || len(entries) != 0 { t.Fatalf("scratch not cleaned: %v %v", entries, err) }
}

func runChecksSnapshotRace(t *testing.T, mode string) {
	t.Helper()
	r := newVersionRepo(t)
	anchor := r.commit("anchor")
	r.git("tag", "-a", "v2.4.7", "-m", "original")
	tagOID := r.git("rev-parse", "refs/tags/v2.4.7")
	r.git("tag", "v1.0.0")
	sha := r.commit("+semver: minor")
	r.git("checkout", "--detach", sha)
	switch mode {
	case "tag_head": r.git("tag", "-f", "v2.4.7", sha)
	case "alias_same": r.git("tag", "2.4.7", anchor)
	case "alias_conflict": r.git("tag", "2.4.7", sha)
	case "component_limit": r.git("tag", "v65534.2.3", sha)
	case "component_invalid": r.git("tag", "v65535.0.0", sha)
	case "component_overflow": r.git("tag", "v65534.65534.65534", sha)
	}
	refs := r.git("show-ref", "--tags")
	bin := t.TempDir()
	origin := filepath.Join(bin, "origin.git")
	if out, err := exec.Command("git", "clone", "--bare", "--quiet", r.dir, origin).CombinedOutput(); err != nil { t.Fatalf("clone: %v: %s", err, out) }
	resolver, err := os.ReadFile(filepath.Join(root(t), "ci/woodpecker/version.sh")); if err != nil { t.Fatal(err) }
	dir := filepath.Join(r.dir, "ci/woodpecker")
	if err := os.MkdirAll(dir, 0700); err != nil { t.Fatal(err) }
	if err := os.WriteFile(filepath.Join(dir, "version-real.sh"), resolver, 0700); err != nil { t.Fatal(err) }
	record := filepath.Join(bin, "version")
	wrapper := "#!/bin/bash\nset -o pipefail\nbash "+strconv.Quote(filepath.Join(dir, "version-real.sh"))+" | tee "+strconv.Quote(record)+"\n"
	if strings.HasPrefix(mode, "resolver_") {
		payload := map[string]string{
			"resolver_two_lines": "2.5.0\n2.5.0\n",
			"resolver_unterminated": "2.5.0",
			"resolver_wrong_mode": "2.5.0-1\n",
			"resolver_nonzero": "2.5.0\n",
		}[mode]
		wrapper = "#!/bin/bash\n: > "+strconv.Quote(record)+"\nprintf %b "+strconv.Quote(payload)+"\n"
		if mode == "resolver_nonzero" { wrapper += "exit 1\n" }
	}
	if err := os.WriteFile(filepath.Join(dir, "version.sh"), []byte(wrapper), 0700); err != nil { t.Fatal(err) }
	realGit, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
	bare := strconv.Quote(realGit)+" --git-dir="+strconv.Quote(origin)
	change := ""
	switch mode {
	case "add": change = bare+" update-ref refs/tags/v3.0.0 "+sha
	case "delete": change = bare+" update-ref -d refs/tags/v2.4.7"
	case "move", "fetch_mismatch", "post_advertisement": change = bare+" update-ref refs/tags/v2.4.7 "+sha
	case "reannotate": change = bare+" -c user.name=fixture -c user.email=fixture@example.invalid tag -f -a v2.4.7 -m changed "+anchor
	case "local_cache": change = strconv.Quote(realGit)+" -C "+strconv.Quote(r.dir)+" update-ref refs/tags/v2.4.7 "+sha
	}
	counter, listing := filepath.Join(bin, "counter"), filepath.Join(bin, "listing")
	publication := filepath.Join(bin, "publication")
	proxy := "#!/bin/bash\nargs=(); operation=\nfor arg in \"$@\"; do case \"$arg\" in ls-remote|fetch) operation=$arg;; push|tag|receive-pack|send-pack) echo \"$*\" >> "+strconv.Quote(publication)+"; exit 91;; https://github.com/konstitech/NETDeck.git) arg="+strconv.Quote(origin)+";; esac; args+=(\"$arg\"); done\ncase \" $* \" in *' update-ref '*' refs/tags/'*) echo \"$*\" >> "+strconv.Quote(publication)+"; exit 91;; esac\nif [[ -n $operation ]]; then export GIT_ALLOW_PROTOCOL=file; fi\n"
	proxy += "if [[ $operation == ls-remote ]]; then\n n=0; [[ ! -f "+strconv.Quote(counter)+" ]] || read -r n < "+strconv.Quote(counter)+"\n n=$((n+1)); echo \"$n\" > "+strconv.Quote(counter)+"\n"
	if mode == "fetch_mismatch" { proxy += " if (( n == 2 )); then "+bare+" update-ref refs/tags/v2.4.7 "+tagOID+" || exit; fi\n" }
	proxy += " "+strconv.Quote(realGit)+" \"${args[@]}\" > "+strconv.Quote(listing)+" || exit\n"
	if mode == "reorder" { proxy += " if (( n == 2 )); then tac "+strconv.Quote(listing)+"; else cat "+strconv.Quote(listing)+"; fi\n" } else { proxy += " cat "+strconv.Quote(listing)+"\n" }
	switch mode {
	case "add", "delete", "move", "reannotate", "fetch_mismatch": proxy += " if (( n == 1 )); then "+change+" >/dev/null || exit; fi\n"
	case "post_advertisement", "local_cache": proxy += " if (( n == 2 )); then "+change+" >/dev/null || exit; fi\n"
	}
	proxy += " exit 0\nfi\nexec "+strconv.Quote(realGit)+" \"${args[@]}\"\n"
	if err := os.WriteFile(filepath.Join(bin, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
	success := mode == "reorder" || mode == "post_advertisement" || mode == "local_cache"
	goDouble := "#!/bin/sh\nexit 1\n"
	if success {
		goDouble = "#!/bin/sh\nexit 0\n"
		compiler, err := exec.LookPath("clang"); if err != nil { compiler, err = exec.LookPath("cc") }; if err != nil { t.Fatal(err) }
		source := filepath.Join(bin, "fixture.c")
		if err := os.WriteFile(source, []byte("#include <stdio.h>\nint main(void) { fputs(\"NDK001: This initialization build does not accept arguments.\\n\", stderr); return 2; }\n"), 0600); err != nil { t.Fatal(err) }
		for _, args := range [][]string{{source, "-o", filepath.Join(bin, "app")}, {"-shared", "-fPIC", source, "-o", filepath.Join(bin, "libonigwrap.so")}} {
			if out, err := exec.Command(compiler, args...).CombinedOutput(); err != nil { t.Fatalf("compiler: %v: %s", err, out) }
		}
		pkg := filepath.Join(bin, "packages/onigwrap/1.0.0")
		native := filepath.Join(pkg, "runtimes/linux-x64/native")
		if err := os.MkdirAll(native, 0700); err != nil { t.Fatal(err) }
		lib, err := os.ReadFile(filepath.Join(bin, "libonigwrap.so")); if err != nil { t.Fatal(err) }
		if err := os.WriteFile(filepath.Join(native, "libonigwrap.so"), lib, 0600); err != nil { t.Fatal(err) }
		if err := os.WriteFile(filepath.Join(pkg, "THIRD-PARTY-NOTICES.TXT"), []byte("notice\n"), 0600); err != nil { t.Fatal(err) }
		assets := filepath.Join(r.dir, "src/konstitech.DotNetDeck.Tui/obj/project.assets.json")
		if err := os.MkdirAll(filepath.Dir(assets), 0700); err != nil { t.Fatal(err) }
		data, err := json.Marshal(map[string]any{"libraries": map[string]any{"Onigwrap/1.0.0": map[string]string{"path": "onigwrap/1.0.0"}}, "packageFolders": map[string]any{filepath.Join(bin, "packages") + "/": map[string]any{}}}); if err != nil { t.Fatal(err) }
		if err := os.WriteFile(assets, data, 0600); err != nil { t.Fatal(err) }
		tool := ".github/scripts/linux-artifact.sh"
		data, err = os.ReadFile(filepath.Join(root(t), tool)); if err != nil { t.Fatal(err) }
		if err := os.MkdirAll(filepath.Join(r.dir, filepath.Dir(tool)), 0700); err != nil { t.Fatal(err) }
		if err := os.WriteFile(filepath.Join(r.dir, tool), data, 0700); err != nil { t.Fatal(err) }
		dotnet := "#!/bin/sh\nprintf '%s\\n' \"$*\" >> "+strconv.Quote(filepath.Join(bin, "calls"))+"\nif [ \"$1\" = publish ]; then\nwhile [ \"$1\" != -o ]; do shift; done; shift\nmkdir -p \"$1\"\ncp "+strconv.Quote(filepath.Join(bin, "app"))+" \"$1/dotnet-deck\"\ncp "+strconv.Quote(filepath.Join(bin, "libonigwrap.so"))+" \"$1/libonigwrap.so\"\nfi\n"
		if err := os.WriteFile(filepath.Join(bin, "dotnet"), []byte(dotnet), 0700); err != nil { t.Fatal(err) }
	}
	if err := os.WriteFile(filepath.Join(bin, "go"), []byte(goDouble), 0700); err != nil { t.Fatal(err) }
	if err := os.WriteFile(filepath.Join(bin, "docker"), []byte("#!/bin/sh\necho \"$*\" >> "+strconv.Quote(publication)+"\nexit 91\n"), 0700); err != nil { t.Fatal(err) }
	runs := 1; if mode == "replay" { runs = 2 }
	for i := range runs {
		workspace := r.dir
		if i == 1 {
			workspace = filepath.Join(t.TempDir(), "checkout")
			if out, err := exec.Command("git", "clone", "--quiet", origin, workspace).CombinedOutput(); err != nil { t.Fatalf("second clone: %v: %s", err, out) }
			if out, err := exec.Command("git", "-C", workspace, "checkout", "--detach", sha).CombinedOutput(); err != nil { t.Fatalf("second checkout: %v: %s", err, out) }
			secondDir := filepath.Join(workspace, "ci/woodpecker")
			if err := os.MkdirAll(secondDir, 0700); err != nil { t.Fatal(err) }
			if err := os.WriteFile(filepath.Join(secondDir, "version.sh"), []byte(wrapper), 0700); err != nil { t.Fatal(err) }
		}
		cmd := exec.Command("bash", filepath.Join(root(t), "ci/woodpecker/linux-checks.sh"))
		cmd.Dir = workspace
		cmd.Env = []string{"PATH="+bin+":"+os.Getenv("PATH"), "CI_REPO=konstitech/NETDeck", "CI_PIPELINE_NUMBER=42", "CI_PIPELINE_EVENT=push", "CI_COMMIT_BRANCH=main", "CI_COMMIT_REF=refs/heads/main", "CI_COMMIT_SHA="+sha}
		out, err := cmd.CombinedOutput()
		exit, ok := err.(*exec.ExitError)
		mismatch := mode == "add" || mode == "delete" || mode == "move" || mode == "reannotate" || mode == "fetch_mismatch"
		want := "netdeck_linux_checks result=failed phase=go_tests reason=failed\n"
		invalidVersion := mode == "alias_conflict" || mode == "component_invalid" || mode == "component_overflow" || strings.HasPrefix(mode, "resolver_")
		if invalidVersion { want = "netdeck_linux_checks result=failed phase=version reason=invalid\n" }
		if mismatch { want = "netdeck_linux_checks result=failed phase=snapshot reason=snapshot_mismatch\n" }
		if success {
			if err != nil || !strings.HasSuffix(string(out), "netdeck_linux_checks result=ok phase=complete reason=none\n") { t.Fatalf("run %d: %q, %v", i, out, err) }
			if !probeChecksHandoff(workspace, checksHandoffMetadata{"konstitech/NETDeck", "push", "main", "refs/heads/main", sha, "42", true}) { t.Fatal("successful snapshot did not produce an eligible handoff") }
			calls, err := os.ReadFile(filepath.Join(bin, "calls")); if err != nil || strings.Count(string(calls), "\n") != 4 || !strings.Contains(string(calls), "Version=2.5.0") { t.Fatalf("build calls: %q, %v", calls, err) }
		} else if !ok || exit.ExitCode() != 1 || string(out) != want { t.Fatalf("run %d: %q, %v; want %q", i, out, err, want) }
		value, err := os.ReadFile(record)
		if mismatch {
			if !os.IsNotExist(err) { t.Fatalf("resolver unexpectedly called: %q, %v", value, err) }
		} else if invalidVersion {
			if err != nil || len(value) != 0 { t.Fatalf("invalid version leaked: %q, %v", value, err) }
		} else {
			expected := "2.5.0\n"
			if mode == "tag_head" { expected = "2.4.8\n" }; if mode == "component_limit" { expected = "65534.2.4\n" }
			if err != nil || string(value) != expected { t.Fatalf("snapshot version: %q, %v; want %q", value, err, expected) }
		}
	}
	if _, err := os.Stat(publication); !os.IsNotExist(err) { t.Fatalf("publication attempted: %v", err) }
	if mode != "local_cache" && r.git("show-ref", "--tags") != refs { t.Fatal("producer modified checkout tags") }
}

// Each fault is injected at the actual Git boundary, never at the normalizer.
func runChecksSnapshotProtocol(t *testing.T, seam, fault string) {
	t.Helper()
	r := newVersionRepo(t)
	anchor := r.commit("anchor")
	r.git("tag", "-a", "v2.4.7", "-m", "release")
	tagOID := r.git("rev-parse", "refs/tags/v2.4.7")
	sha := r.commit("second")
	r.git("checkout", "--detach", sha)
	bin := t.TempDir()
	origin := filepath.Join(bin, "origin.git")
	if out, err := exec.Command("git", "clone", "--bare", "--quiet", r.dir, origin).CombinedOutput(); err != nil { t.Fatalf("clone: %v: %s", err, out) }
	originRefs, err := exec.Command("git", "--git-dir="+origin, "show-ref").Output(); if err != nil { t.Fatal(err) }
	checkoutRefs := r.git("show-ref")
	resolver, err := os.ReadFile(filepath.Join(root(t), "ci/woodpecker/version.sh")); if err != nil { t.Fatal(err) }
	dir := filepath.Join(r.dir, "ci/woodpecker")
	if err := os.MkdirAll(dir, 0700); err != nil { t.Fatal(err) }
	if err := os.WriteFile(filepath.Join(dir, "version-real.sh"), resolver, 0700); err != nil { t.Fatal(err) }
	resolverMarker := filepath.Join(bin, "resolver")
	wrapper := "#!/bin/bash\n: > "+strconv.Quote(resolverMarker)+"\nexec bash "+strconv.Quote(filepath.Join(dir, "version-real.sh"))+"\n"
	if err := os.WriteFile(filepath.Join(dir, "version.sh"), []byte(wrapper), 0700); err != nil { t.Fatal(err) }
	row := tagOID + "\trefs/tags/v2.4.7\n"
	response := map[string]string{
		"duplicate_equal": row + row,
		"duplicate_different": row + anchor + "\trefs/tags/v2.4.7\n",
		"truncated": strings.TrimSuffix(row, "\n"),
		"nul": tagOID + "\trefs/tags/v2.4.7\x00\n",
		"extra_field": tagOID + "\trefs/tags/v2.4.7\textra\n",
		"peeled": tagOID + "\trefs/tags/v2.4.7^{}\n",
	}[fault]
	responsePath := filepath.Join(bin, "response")
	if err := os.WriteFile(responsePath, []byte(response), 0600); err != nil { t.Fatal(err) }
	realGit, err := exec.LookPath("git"); if err != nil { t.Fatal(err) }
	counter, invoked, forbidden := filepath.Join(bin, "counter"), filepath.Join(bin, "injected"), filepath.Join(bin, "forbidden")
	action := "cat "+strconv.Quote(responsePath)+"; exit 0"
	if fault == "failure" { action = "echo secret-sentinel >&2; exit 1" }
	if fault == "warning" { action = "echo secret-sentinel >&2; exit 0" }
	if fault == "missing" { action = "while read -r oid; do printf '%s missing\\n' \"$oid\"; done; exit 0" }
	proxy := `#!/bin/bash
args=(); operation=; url=0
for arg in "$@"; do
 case "$arg" in
 ls-remote|fetch) operation=$arg;;
 push|tag|receive-pack|send-pack) echo "$*" >> `+strconv.Quote(forbidden)+`; exit 91;;
 https://github.com/konstitech/NETDeck.git) arg=`+strconv.Quote(origin)+`; url=1;;
 *://*) echo "$*" >> `+strconv.Quote(forbidden)+`; exit 91;;
 esac
 args+=("$arg")
done
case " $* " in *" update-ref "*" refs/tags/"*) echo "$*" >> `+strconv.Quote(forbidden)+`; exit 91;; esac
point=
if [[ $operation == ls-remote ]]; then
 n=0; [[ ! -f `+strconv.Quote(counter)+` ]] || read -r n < `+strconv.Quote(counter)+`
 n=$((n+1)); echo "$n" > `+strconv.Quote(counter)+`
 if (( n == 1 )); then point=before; else point=after; fi
elif [[ $operation == fetch ]]; then point=fetch
elif [[ " $* " == *" for-each-ref "* && " $* " == *" --format=%(objectname)%09%(refname) "* ]]; then point=local
elif [[ " $* " == *" cat-file "* && " $* " == *" --batch-check="* ]]; then point=peel
fi
if [[ -n $operation ]]; then
 [[ $url == 1 ]] || { echo "$*" >> `+strconv.Quote(forbidden)+`; exit 91; }
 export GIT_ALLOW_PROTOCOL=file
fi
if [[ $point == `+strconv.Quote(seam)+` ]]; then
 : > `+strconv.Quote(invoked)+`
 `+action+`
fi
exec `+strconv.Quote(realGit)+` "${args[@]}"
`
	if err := os.WriteFile(filepath.Join(bin, "git"), []byte(proxy), 0700); err != nil { t.Fatal(err) }
	for _, name := range []string{"go", "dotnet", "docker"} {
		double := "#!/bin/sh\necho "+strconv.Quote(name)+" >> "+strconv.Quote(forbidden)+"\nexit 91\n"
		if err := os.WriteFile(filepath.Join(bin, name), []byte(double), 0700); err != nil { t.Fatal(err) }
	}
	ctx, cancel := context.WithTimeout(context.Background(), 10*time.Second); defer cancel()
	cmd := exec.CommandContext(ctx, "bash", filepath.Join(root(t), "ci/woodpecker/linux-checks.sh"))
	cmd.Dir = r.dir
	cmd.Env = []string{"PATH="+bin+":"+os.Getenv("PATH"), "CI_REPO=konstitech/NETDeck", "CI_PIPELINE_NUMBER=42", "CI_PIPELINE_EVENT=push", "CI_COMMIT_BRANCH=main", "CI_COMMIT_REF=refs/heads/main", "CI_COMMIT_SHA="+sha}
	out, err := cmd.CombinedOutput()
	if ctx.Err() != nil { t.Fatal("producer timed out") }
	exit, ok := err.(*exec.ExitError)
	phase, reason := "snapshot", "snapshot_protocol"
	if fault == "failure" || fault == "warning" { reason = "snapshot_transport" }
	if fault == "missing" { phase, reason = "version", "invalid" }
	want := "netdeck_linux_checks result=failed phase="+phase+" reason="+reason+"\n"
	if !ok || exit.ExitCode() != 1 || string(out) != want { t.Fatalf("got %q, %v; want %q", out, err, want) }
	if _, err := os.Stat(invoked); err != nil { t.Fatalf("fault seam not reached: %v", err) }
	_, resolverErr := os.Stat(resolverMarker)
	if (fault == "missing") != (resolverErr == nil) { t.Fatalf("unexpected resolver invocation: %v", resolverErr) }
	if _, err := os.Stat(forbidden); !os.IsNotExist(err) { t.Fatalf("downstream or publication invoked: %v", err) }
	if _, err := os.Lstat(filepath.Join(r.dir, "artifacts/linux-x64")); !os.IsNotExist(err) { t.Fatalf("unexpected handoff: %v", err) }
	if r.git("show-ref") != checkoutRefs { t.Fatal("checkout refs changed") }
	after, err := exec.Command("git", "--git-dir="+origin, "show-ref").Output()
	if err != nil || !bytes.Equal(after, originRefs) { t.Fatalf("origin refs changed: %v", err) }
}
