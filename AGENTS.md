# AGENTS.md

Working notes for any agent (human or model) changing this repository. The
product-facing description lives in `README.md`; this file is the house rules.

## What this is

`winkit` is a single-binary Windows toolkit for scriptable automation: one
two-level command tree (`winkit <domain> <action>`) that always answers with a
machine-readable JSON envelope. Roughly 6.3k lines of Rust, no async runtime, no
FFI wrapper crate — `domains/*` calls Win32 through the `windows` crate directly.

## Toolchain

Rust 1.85+ (edition 2024), Windows 10+. Node is needed **only** for Markdown
formatting; the crate itself has no JavaScript dependency.

## Commands

| Task                       | Command                                     |
| -------------------------- | ------------------------------------------- |
| Build                      | `cargo build`                               |
| Test (unit)                | `cargo test --bins`                         |
| Test (all, incl. contract) | `cargo test`                                |
| Format Rust                | `cargo fmt`                                 |
| Check Rust formatting      | `cargo fmt --check`                         |
| Lint (gate)                | `cargo clippy --all-targets -- -D warnings` |
| Format Markdown            | `npx prettier@3 --write "**/*.md"`          |
| Check Markdown             | `npx prettier@3 --check "**/*.md"`          |

Before you call any change finished, all four of these must pass:

```sh
cargo fmt --check
cargo clippy --all-targets -- -D warnings
cargo test --bins
npx prettier@3 --check "**/*.md"
```

`cargo test` (without `--bins`) additionally runs `tests/cli_contract.rs` against
the real binary on a real desktop. It is read-only and `--dry-run` only, so it is
safe, but it does need an interactive Windows session.

## Version control (Jujutsu)

This is a **colocated jj repo**: `.git` and `.jj` sit side by side at the root and
`jj` owns the working copy. Git is only the storage layer underneath, so drive
the repository with `jj` and leave `git` to read-only queries.

- `@` is the working-copy commit, amended on every `jj` invocation. There is no
  index, so `git add` means nothing here. Do not run `git commit`, `git add`,
  `git checkout`, `git switch`, `git stash` or `git reset` — they write behind
  jj's back and desynchronise the working copy. `git status` / `git log` are
  harmless but are rarely the right tool.
- `main` is the only bookmark, and it is the trunk. A change is finished when the
  four gates in **Commands** pass; only then move the bookmark with
  `jj bookmark set main -r @`.
- One change, one purpose. Describe it with `jj describe -m "..."` in the style
  already in the history: `<emoji> <type>: <summary>`, where `type` is one of
  `feat`, `fix`, `docs`, `refactor`, `test`, `chore`, `perf`; the summary is
  imperative and stays under ~72 characters, e.g.
  `✨ feat: add winkit, a single-binary Windows toolkit for AI agents`.
- Begin the next piece of work with `jj new`. Do not keep editing a described
  commit that belongs to another task. Rewriting history you did not just create
  (`jj abandon`, `jj split -r <other>`, `jj squash -r <other>`) is off-limits;
  `jj undo` is for the mistake you made thirty seconds ago, not for tidying up.
- Conflicts are a legal state in jj and will be committed if asked. Before
  moving `main`, `jj log -r 'conflicts()'` must be empty.
- The working copy is snapshotted before every command, so whatever a build
  writes gets tracked unless it is ignored. `target/` and `.workbuddy/` are in
  `.gitignore` — keep them there. `jj file untrack` is the tool for a generated
  file that slipped in.
- This checkout has no `jj git remote`. Do not add one, do not push.

## Formatting rules

- **Rust**: `rustfmt.toml` is authoritative — `style_edition = "2024"`,
  `max_width = 100`, LF endings, field-init shorthand. Never hand-wrap code to
  match a width; run `cargo fmt` and let it decide.
- **Markdown**: `.prettierrc.json` is authoritative — `printWidth = 100`,
  `proseWrap = "preserve"` (do not re-flow paragraphs by hand, and do not expect
  prettier to), LF endings. `.prettierignore` keeps prettier away from `target/`,
  `.workbuddy/` and from Rust/TOML.
- **TOML** (`Cargo.toml`, `src/tweaks/*.toml`) has no automatic formatter here.
  Keep it hand-aligned and alphabetically sorted within blocks.
- **Line endings**: LF everywhere, enforced by `.gitattributes`. If Git reports
  whole-file changes, something re-encoded the file to CRLF — fix the file, not
  the attribute.

## Lint policy

Lint levels are declared in `Cargo.toml` under `[lints.rust]` and `[lints.clippy]`,
not passed as CLI flags, so `cargo build`, `cargo clippy` and rust-analyzer all
agree. `clippy.toml` holds only what the lint levels cannot express (MSRV,
test-only unwrap allowance).

The baseline is `clippy::all` + `clippy::pedantic`, with two kinds of exceptions:

1. **FFI vocabulary** — raw-pointer borrows and `as` numeric casts exist because
   Win32 signatures are shaped that way (`borrow_as_ptr`, `ref_as_ptr`,
   `cast_*`). These are allowed globally.
2. **Documented no-ops for readability** — `map_unwrap_or`,
   `redundant_closure_for_method_calls`, `needless_pass_by_value`,
   `wildcard_imports`. Same semantics, shorter form.

Everything else is a real warning and must be fixed, not silenced.
`unwrap_used` / `expect_used` / `print_stdout` / `print_stderr` are on top of the
presets on purpose:

- `unwrap`/`expect` are denied in production code because the release profile is
  `panic = "abort"` — a panic prints nothing and exits 134, which is
  indistinguishable from a crash for the calling agent.
- Printing is confined to `output.rs` (the envelope and the table renderer) and
  to the interactive prompt in `util::confirm`. Anything else writing to stdout
  corrupts the one-JSON-object-per-invocation contract.

Do not add `#[allow(...)]` to make a warning disappear. If a lint is genuinely
wrong for the codebase, allow it in `Cargo.toml` with a comment saying why, so
the exemption is visible once instead of scattered across files. A narrow
`#[allow]` on a single item is acceptable when the reason is local (see
`reg_cmd` and its `too_many_lines` note).

## Code conventions

- **The envelope is the contract.** Every command returns `serde_json::Value`;
  `main.rs` wraps it. Never print from a domain, never return a bare `Ok(())`.
- **One dry-run gate.** Every mutating command is dispatched through
  `guarded` / `guarded_transient` in `main.rs`. A new mutating action that
  bypasses the gate is a bug, not a shortcut — the preview must resolve its
  target for real so it fails exactly where the real call would.
- **Errors carry meaning.** Use `WinError` variants; exit codes are derived from
  `WinError::code()`, so never set a status manually. `hint()` is a proposed next
  step, not a restatement of the message.
- **Adding a domain** touches three files: the actions in `cli.rs`, the Win32
  calls in `domains/<name>.rs`, and one dispatch arm in `main.rs`.
- **Adding a tweak** touches one TOML file in `src/tweaks/` and nothing else —
  presets are data, not code. Anything with `risk = "high"` requires `--yes`.
- **Tests live next to the decision they cover**, in a `#[cfg(test)] mod tests`
  in the same file. Pure helpers (parsers, selectors, classifications) are
  expected to arrive with tests. Contract-level promises go in
  `tests/cli_contract.rs`.
- **Comments explain why.** The doc comments state the Win32 behaviour that
  forced the choice (UIPI, cloaked windows, `GetProcessTimes` being cumulative).
  Restating what the code does is noise.
- **No new dependencies without a reason in the diff.** The binary is 965 KB and
  the only non-essential dependency is `png`, for `screenshot`.

## Rust specifics

- `unsafe` is unavoidable, so it is kept narrow: one call per block, with the
  block scoped to the single FFI call rather than wrapping surrounding logic.
- Every `unsafe` block assumes the caller checked its preconditions; when the
  reason is not obvious, say so in a comment above the block.
- `edition = "2024"`: `unsafe fn` bodies are not implicitly unsafe
  (`unsafe_op_in_unsafe_fn` is denied). Be explicit inside them.

## Do not

- Do not commit `target/`, `.jj/`, or `.workbuddy/`.
- Do not repair a jj mistake with git (`git reset`, `git checkout -- file`). Fix it
  inside jj: `jj undo`, or `jj op log` + `jj op restore <op>` when the undo has
  already been undone.
- Do not reformat unrelated files in the same change; a formatting-only commit
  should contain formatting only.
- Do not "fix" a clippy warning by restructuring Win32 calls without knowing the
  API's failure modes — check the docs first.
- Do not change the JSON shape, error codes or exit codes without updating
  `README.md`, `schema.rs` and `tests/cli_contract.rs` together.
