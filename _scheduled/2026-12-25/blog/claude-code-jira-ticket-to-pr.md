# Claude Code + Jira: from ticket to a green PR, with a human on every outward step

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html
- Summary: A Claude Code skill that takes a Jira ticket to a green PR. The agent runs the loop; you approve every push, comment and merge. Example repo included.

Duong Quang Hung · 25 December 2026 · Example code: [ai-workflow-example](https://github.com/HungGithubUser/ai-workflow-example) (19 unit tests, Node 20+)

AI coding agents are fast at the part you can check: writing code and running tests locally. The risky part is what happens outside your machine: pushing a branch, opening a pull request, commenting on it, merging it. Those steps are visible to other people and hard to take back. This post walks through a small example repo that sets up Claude Code to take a Jira ticket to a green PR, with a human approving every outward step. I have not run the full loop against a real Jira project and a real PR yet; the Limits section says what is and is not checked. The code is at [ai-workflow-example](https://github.com/HungGithubUser/ai-workflow-example). It is five files that matter: a skill, a settings file, a Jira script, its tests and a README.

## The flow

```
ticket → branch → failing tests → implementation → PR → CI / review loop → human merges
```

Everything up to the push happens on your machine, apart from the read-only Jira request. After that, the agent works on the PR but never has the last word: it asks before each push and comment, and it is told never to merge. The next sections cover the skill, the script and the settings.

## The skill: one file, ten steps

The workflow lives in `.claude/skills/ticket-to-pr/SKILL.md`. It is plain instructions, and you start it with `/ticket-to-pr DEMO-123`. The rules sit at the top, before the steps (line breaks changed for width):

```markdown
- Never run `gh pr merge`. Merging is the human's job.
- Ask the human and wait for a yes before: `git push`, `gh pr create`,
  `gh pr comment`, replying to review threads, or anything irreversible
  (force push, deleting branches, rewriting history).
- Never write tokens or credentials to a file or print them. Jira credentials
  live in environment variables only.
```

The steps then follow the flow above. Two of them are worth quoting because they shape the result. Step 2 makes the agent restate the acceptance criteria and ask instead of guessing when they are ambiguous. Step 4 reads (line breaks changed for width):

```markdown
4. **Write failing tests first.** One test per acceptance criterion at least.
   Run the test command and confirm the new tests fail for the right reason.
   Show the human the failure.
```

A test that has never failed proves nothing, and "for the right reason" is the part an agent tends to skip. Step 5 asks for the smallest change that makes the tests pass, without refactoring unrelated code, which keeps the diff reviewable.

### Why `disable-model-invocation: true`

The skill's front matter sets `disable-model-invocation: true`. Without it, Claude can decide on its own that a request like "implement DEMO-123" matches the skill and start it; with it, the skill runs only when you type the slash command.

## Reading the ticket: why ADF becomes Markdown

Step 1 runs `node scripts/jira-ticket.mjs <KEY>`. The script calls the Jira Cloud REST API v3 and prints the issue as Markdown: key, summary, type, status, priority, labels and description. It has no dependencies and needs Node 20 or later.

The conversion is there because API v3 returns the description as Atlassian Document Format (ADF), a nested JSON tree of nodes and marks. Markdown is compact and readable for both the model and you, and much shorter than the ADF tree. The entry point is small; it delegates to a few mutually recursive helpers:

```javascript
export function adfToMarkdown(doc) {
  if (!doc || !Array.isArray(doc.content)) return '';
  return blocks(doc.content);
}
```

It handles paragraphs, headings, bullet and ordered lists (nested too), code blocks, bold, italic, code and link marks, and hard breaks. Mentions become their display text, emoji their text or short name, inline cards their URL, and media `[attachment]`. Panels and blockquotes keep their paragraphs (blockquotes with a `> ` prefix), tables become Markdown tables with the first row as header, and rules become `---`. Unknown nodes with children are converted as blocks; unknown leaf nodes become empty. Credentials come from `JIRA_BASE_URL`, `JIRA_EMAIL` and `JIRA_API_TOKEN`. The script reads them at runtime and never prints them. If any is missing it exits with a message, and the skill says to stop and tell the human instead of improvising.

## The permissions: allow, ask, deny

The skill's rules are instructions, and an instruction can be ignored or misread. `.claude/settings.json` adds a second layer that Claude Code enforces. It has three lists.

**Allow**, with no prompt: the commands that only read or only change the local working copy.

(line breaks changed for width)

```json
"allow": [
  "Bash(node scripts/jira-ticket.mjs *)",
  "Bash(node --test *)",
  "Bash(npm test *)",
  "Bash(git status *)", "Bash(git diff *)", "Bash(git log *)",
  "Bash(git switch -c *)", "Bash(git add *)", "Bash(git commit *)",
  "Bash(gh pr checks *)", "Bash(gh pr view *)",
  "Bash(gh api repos/*/pulls/*/comments)",
  "Bash(gh api repos/*/pulls/*/reviews)"
]
```

**Ask**, a prompt every time: `git push`, `gh pr create` and `gh pr comment`. These are the outward steps.

**Deny**, never: `gh pr merge` in two spellings, `gh api *merge*`, and force pushes in several forms (`-f`, `--force`). The pattern `git push *+*` denies any `+` in a push command, which also blocks branch names containing `+`.

Now the caveat, which the README also states: pattern rules on Bash arguments are a guardrail, not a guarantee. They match on the text of the command. An unusual spelling, a wrapper script, an alias or a different tool that reaches the same API can slip past a pattern, and if one does, the deny list does not stop a merge. If merging must be impossible, that belongs in the repository itself, not in the token. A fine-grained token has no merge permission to leave out: merging a pull request needs `Contents: write`, the same permission as `git push` ([GitHub's list](https://docs.github.com/en/rest/authentication/permissions-required-for-fine-grained-personal-access-tokens)). And with plain `gh auth login` the agent acts as you, so a rule that lets you merge lets it merge. Two things together do work. First, give the agent its own GitHub account with the Write role (not Admin) on the repository, and put that account's fine-grained token (Contents and Pull requests: read and write) in `GH_TOKEN`. Second, protect the target branch with a ruleset or a branch protection rule: **Require a pull request before merging** with **Required approvals** set to 1 and **Require approval of the most recent reviewable push** ticked, and keep the agent's account off the ruleset's bypass list (in a classic branch protection rule, tick **Do not allow bypassing the above settings**). GitHub does not let an author approve their own pull request, so the agent's PR cannot be merged until you approve it from your account, and a push after your approval needs a new approval. What you approved can then be merged by either account. On a private repository, rulesets and protected branches need a paid GitHub plan. Prompting differs by permission mode; check the [permissions docs](https://code.claude.com/docs/en/permissions) for yours.

## The PR, and waiting for CI

At step 8 the agent asks for approval, pushes, and opens the PR with `gh pr create`. The title starts with the ticket key. The body links the ticket and lists each acceptance criterion with the test that covers it, so the reviewer starts from the same list the agent worked from.

Step 9 is the loop. CI is watched with:

```bash
gh pr checks --watch --fail-fast
```

`--watch` blocks and refreshes until the checks finish, and `--fail-fast` returns as soon as one fails, so the agent can read the failing log without waiting for the slow jobs. With `--watch` it waits and exits 0 only if all checks pass, non-zero if any fail. Without it, a pending run exits 8, a failure 1, and a PR whose CI hasn't started yet can exit 1 with "no checks reported". If CI outlasts your shell tool's timeout, run it in the background or re-run it. For a failing check, the skill says: read the log, fix locally, run the tests, commit, then ask before pushing.

## Review comments: two places to look

This is a detail that is easy to get wrong. `gh pr view --comments` shows the conversation and the review summaries. It does not show *inline* comments, the ones attached to a line of the diff. Those are a separate resource in the GitHub API, so the skill reads them explicitly:

```bash
gh api repos/{owner}/{repo}/pulls/<n>/comments    # inline comments
gh api repos/{owner}/{repo}/pulls/<n>/reviews     # review summaries and states
```

Note that `gh api` returns 30 items per page unless you add `--paginate`, which the allow pattern won't match, so it prompts. Without these calls, an agent can report "no comments" on a PR that has five line-level requests. For each comment the skill has the agent propose the code change and a draft reply for the human. A reply is posted only after approval. If the same failure survives three attempts, the agent stops and reports instead of looping. When checks are green and every comment is addressed, step 10 summarises the change and tells you the PR is ready for you to merge. The REST calls list comments but don't say whether a thread is resolved, so the agent addresses every comment and you check the threads before merging.

## Limits

- **I have not run the full loop against a real Jira project and a real PR yet.** The converter has 19 unit tests (`node --test`), covering empty input, paragraphs, headings, both list types, nesting, code blocks, marks, hard breaks, mentions, emoji, inline cards, media, panels, blockquotes, tables and rules. The Jira request, the skill and the permission patterns are checked by reading them against the docs, not by running them.
- Jira Cloud only: API v3 with Basic auth and an API token. Self-hosted Jira differs.
- Read-only: the script does not transition tickets or comment on them.
- Written for GitHub and `gh`. Another host needs a different PR step.
- The skill is a set of instructions. You still read the diff and the tests.

## Try it

1. Copy `.claude/skills/ticket-to-pr/` and `scripts/jira-ticket.mjs` into your project; the script is required, because the skill calls it. Merge the `permissions` block from `.claude/settings.json` into your own settings; don't overwrite them.
2. Set the three `JIRA_*` environment variables. Never put them in a file in the repo, and use a token for an account with read access only.
3. Check the script with a key from your own Jira, then run `/ticket-to-pr KEY`.

If a team wants this set up for its own repo and CI, I offer paid help: [hunggithubuser.github.io/reliable-backend](https://hunggithubuser.github.io/reliable-backend/en.html).

* * *

Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, wrote this article and does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
