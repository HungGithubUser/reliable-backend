# Claude Code + Jira: from ticket to pull request, with approval steps

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html
- Summary: A Claude Code skill that takes a Jira ticket to a pull request. It is told to ask before every push and comment, and to leave the merge to you.

Duong Quang Hung · 25 December 2026 · Example code: [ai-workflow-example](https://github.com/HungGithubUser/ai-workflow-example) (19 unit tests, Node 20+)

This is a small Claude Code skill for developers who use Jira Cloud and GitHub. You type one command:

```
/ticket-to-pr DEMO-123
```

The skill tells Claude to read the ticket, write failing tests, make them pass, open a pull request, and follow CI and review comments. It is told to **ask you before every push, pull request and comment**, and to leave the merge to you.

You can copy it from [ai-workflow-example](https://github.com/HungGithubUser/ai-workflow-example): a skill, a settings file and a Jira script. [Try it](https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html#try) has the setup. These files guide the agent but cannot guarantee that it never merges. For that you need [a rule in the repository itself](https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html#merge).

I have not run the full loop against a real Jira project and a real PR yet. [Limits](https://hunggithubuser.github.io/reliable-backend/blog/claude-code-jira-ticket-to-pr.html#limits) says what is and is not checked.

## The flow: local until the first push

```
ticket → branch → failing tests → implementation → PR → CI / review loop → human merges
```

Nothing is changed in GitHub or Jira before the first push: the only Jira request is read-only, and the branch, tests and commits stay on your machine. Claude Code does send what it reads, including the ticket and your code, to the Claude model ([data usage](https://code.claude.com/docs/en/data-usage)), so check that your company allows that. After the push, the agent works on the PR but should never have the last word: it is told to ask before each push and comment, and never to merge.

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

The steps then follow the flow above. Two of them shape the result most. Step 2 makes the agent restate the acceptance criteria and ask instead of guessing when they are ambiguous. Step 4 reads (line breaks changed for width):

```markdown
4. **Write failing tests first.** One test per acceptance criterion at least.
   Run the test command and confirm the new tests fail for the right reason.
   Show the human the failure.
```

A test that has never failed proves nothing, and "for the right reason" is the part an agent tends to skip. Step 5 asks for the smallest change that makes the tests pass, without refactoring unrelated code, which keeps the diff reviewable.

### The skill starts only when you type it

The skill's front matter sets `disable-model-invocation: true`. Without it, Claude can decide on its own that a request like "implement DEMO-123" matches the skill and start it. With it, the skill runs only when you type the slash command.

## The Jira script turns the ticket into Markdown

Step 1 runs `node scripts/jira-ticket.mjs <KEY>`. The script calls the Jira Cloud REST API v3 and prints the issue as Markdown: key, summary, type, status, priority, labels and description. It has no dependencies and needs Node 20 or later.

API v3 returns the description as Atlassian Document Format (ADF), a nested JSON tree of nodes and marks. Markdown is much shorter than that tree, and readable for both the model and you. The entry point is small; it delegates to a few mutually recursive helpers:

```javascript
export function adfToMarkdown(doc) {
  if (!doc || !Array.isArray(doc.content)) return '';
  return blocks(doc.content);
}
```

For a made-up issue, the output looks like this:

```markdown
# DEMO-123: Validate email on signup

- Type: Story
- Status: To Do
- Priority: Medium
- Labels: signup

## Description

Signup accepts any text as an email.

### Acceptance criteria

1. An address without `@` is rejected.
2. The form shows why.
```

What it converts:

- **Text:** paragraphs, headings, bullet and ordered lists (nested too), code blocks, bold, italic, code and link marks, and hard breaks.
- **Inline items:** mentions become their display text, emoji their text or short name, inline cards their URL, and media `[attachment]`.
- **Blocks:** panels and blockquotes keep their paragraphs (blockquotes with a `> ` prefix), tables become Markdown tables with the first row as header, and rules become `---`.
- **Unknown nodes:** those with children are converted as blocks; unknown leaf nodes become empty.

Credentials come from `JIRA_BASE_URL`, `JIRA_EMAIL` and `JIRA_API_TOKEN`. The script reads them at runtime and never prints them. If any is missing it exits with a message, and the skill says to stop and tell the human instead of improvising.

### Why not Atlassian's own tools?

They may suit you better. This is from their docs; I have not compared them in use.

- **[Atlassian's MCP server](https://support.atlassian.com/atlassian-rovo-mcp-server/docs/getting-started-with-the-atlassian-remote-mcp-server/)** connects Claude Code to Jira with a browser sign-in, so there is no API token to manage. It can also change things in Jira, within your own permissions. The script here can only read one ticket.
- **[Claude Agent for Jira](https://support.atlassian.com/jira-software-cloud/docs/set-up-claude-agent-for-jira/)** (beta) starts from Jira and typically ends with a draft pull request. It needs a Jira Cloud admin, an Anthropic account with Managed Agents and a GitHub service account. The skill here runs in your own Claude Code session, where you see the failing tests before the code.

## The permissions: allow, ask, deny

The skill's rules are instructions, and an instruction can be ignored or misread. The ticket and the review comments are also text that someone else may have written, and that text can try to steer the agent ([prompt injection](https://code.claude.com/docs/en/security)). So read the ticket before you start the skill, and read each command before you approve it.

`.claude/settings.json` adds a second layer that Claude Code enforces. It has three lists.

**Allow**, with no prompt once you have trusted the folder: commands meant to read, or to work in the local copy (line breaks changed for width). The two test commands run whatever code is in the repo, so they can do as much as that code can.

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

**Ask**, a prompt every time a command matches: `git push`, `gh pr create` and `gh pr comment`. These are outward steps. Another spelling is not caught: Anthropic's docs give `git -C . push origin main` as one that [this push rule does not stop](https://code.claude.com/docs/en/permissions). A reply to a review thread has no rule of its own, so the skill's instruction to ask first covers it.

**Deny**, never: `gh pr merge` in two spellings, `gh api *merge*`, and force pushes in several forms (`-f`, `--force`). The pattern `git push *+*` denies any `+` in a push command, which also blocks branch names containing `+`.

Prompting differs by permission mode; check the [permissions docs](https://code.claude.com/docs/en/permissions) for yours.

### These patterns are a guardrail, not a guarantee

Pattern rules on Bash arguments match on the text of the command, as the README also states. A `*` also matches spaces, so the allow rule that ends in `/comments` is meant for reading, but it can also match a longer command that posts, as long as that command ends the same way. An unusual spelling, a wrapper script, an alias or a different tool that reaches the same API can slip past a pattern, and if one does, the deny list does not stop a merge.

## To make an unapproved merge impossible, protect the branch

If merging must be impossible, that belongs in the repository itself, not in the token. A fine-grained token has no merge permission to leave out: merging a pull request needs `Contents: write`, the same permission as `git push` ([GitHub's list](https://docs.github.com/en/rest/authentication/permissions-required-for-fine-grained-personal-access-tokens)). And with plain `gh auth login` the agent acts as you, so a rule that lets you merge lets it merge.

Use both of these. They come from GitHub's docs; I have not tried this setup with the workflow.

1. **Give the agent its own GitHub account** with the Write role (not Admin) on the repository. Put that account's token in `GH_TOKEN`, and make `git push` use the same account (an HTTPS remote and `gh auth setup-git`). If the push goes out as you, your own approval no longer counts for it. Run the agent where your own GitHub login is not stored (a separate OS user, container or VM): `GH_TOKEN` only overrides a stored `gh` login, so an agent that can reach yours could approve and merge as you. A fine-grained token (Contents and Pull requests: read and write) is the narrower choice, but [GitHub lists two gaps](https://docs.github.com/en/authentication/keeping-your-account-and-data-secure/managing-your-personal-access-tokens): it cannot call the Checks API, so `gh pr checks` may fail with it, and it does not work for an outside or repository collaborator, so the account must be a member of the organization that owns the repository. Where that blocks you, a classic token with the `repo` scope is the fallback. It reaches every repository that account can, so give the account access to nothing else.
2. **Protect the target branch** with a ruleset or a branch protection rule. Tick **Require a pull request before merging** with **Required approvals** set to 1, and **Require approval of the most recent reviewable push**. Keep the agent's account off the ruleset's bypass list (in a classic branch protection rule, tick **Do not allow bypassing the above settings**).

GitHub does not let an author approve their own pull request, so the agent's PR cannot be merged until you approve it from your account, and a push after your approval needs a new approval. What you approved can then be merged by either account.

On a private repository, rulesets and protected branches need a paid GitHub plan.

## The PR, and waiting for CI

At step 8 the agent asks for approval, pushes, and opens the PR with `gh pr create`. The title starts with the ticket key. The body links the ticket and lists each acceptance criterion with the test that covers it, so the reviewer starts from the same list the agent worked from.

Step 9 is the loop. CI is watched with:

```bash
gh pr checks --watch --fail-fast
```

`--watch` blocks and refreshes until the checks finish, then exits 0 only if all checks pass and non-zero if any fail. `--fail-fast` returns as soon as one fails, so the agent can read the failing log without waiting for the slow jobs. If CI outlasts your shell tool's timeout, run it in the background or re-run it.

Right after the PR is opened, CI may not have started yet. Then the command can exit 1 with "no checks reported", also with `--watch`, because it looks up the checks once before it starts waiting. Wait a little and run it again. Without `--watch`, a pending run exits 8 and a failure 1.

For a failing check, the skill says: read the log, fix locally, run the tests, commit, then ask before pushing. If the same failure survives three attempts, the agent stops and reports instead of looping.

## Review comments sit in two places

`gh pr view --comments` shows the conversation and the review summaries. It does not show *inline* comments, the ones attached to a line of the diff. An agent that looks only there can report "no comments" on a PR that has five line-level requests. Inline comments are a separate resource in the GitHub API, so the skill reads them explicitly:

```bash
gh api repos/{owner}/{repo}/pulls/<n>/comments    # inline comments
gh api repos/{owner}/{repo}/pulls/<n>/reviews     # review summaries and states
```

`gh api` returns 30 items per page unless you add `--paginate`, which the allow pattern won't match. In Manual mode it then prompts; in auto mode a classifier decides instead.

For each comment the skill has the agent propose the code change and a draft reply for the human. A reply is posted only after approval. The REST calls list comments but don't say whether a thread is resolved, so the agent addresses every comment and you check the threads before merging.

When checks are green and every comment is addressed, step 10 summarises the change and tells you the PR is ready for you to merge.

## Limits

- **Only the converter is tested.** It has 19 unit tests (`node --test`), covering empty input, paragraphs, headings, both list types, nesting, code blocks, marks, hard breaks, mentions, emoji, inline cards, media, panels, blockquotes, tables and rules. The Jira request, the skill and the permission patterns are checked by reading them against the docs, not by running them.
- Jira Cloud only: API v3 with Basic auth and an API token. Self-hosted Jira differs.
- **It does not read comments, custom fields or the content of attachments.** If your team keeps acceptance criteria in a field of their own, add that field to the script first, or paste them into the chat.
- Read-only: the script does not transition tickets or comment on them.
- Written for GitHub and `gh`. Another host needs a different PR step.
- **On Windows, install Git Bash first.** The permission rules are `Bash(...)` rules, and they [do not restrict Claude Code's PowerShell tool](https://code.claude.com/docs/en/tools-reference#powershell-tool). With Git Bash installed, the deny rules here turn that tool off by default. If you keep PowerShell on, add matching `PowerShell(...)` rules.
- The skill is a set of instructions. You still read the diff and the tests.

## Try it

You need Node 20+, git, Claude Code and the GitHub CLI, signed in as the account the agent will use.

1. Copy `.claude/skills/ticket-to-pr/` and `scripts/jira-ticket.mjs` into your project; the script is required, because the skill calls it. Merge the `permissions` block from `.claude/settings.json` into your own settings; don't overwrite them. Add your own test command to the allow list if it is not `npm test` or `node --test`.

2. Create a Jira API token, for an account with read access only. Never put it in a file in the repo. Create it without scopes: Atlassian serves tokens with scopes from a different URL (`api.atlassian.com`), which this setup does not handle. Tokens [expire after at most a year](https://support.atlassian.com/atlassian-account/docs/manage-api-tokens-for-your-atlassian-account/).

3. In the terminal where you will start Claude Code, set the variables and check the script with a key from your own Jira (Bash or Zsh):

   ```bash
   export JIRA_BASE_URL="https://your-site.atlassian.net"
   export JIRA_EMAIL="you@example.com"
   export JIRA_API_TOKEN="..."
   node scripts/jira-ticket.mjs DEMO-123
   ```

   If it prints your ticket, start Claude Code there and run `/ticket-to-pr` with the same key.

If a team wants this set up for its own repo and CI, I offer paid help: [hunggithubuser.github.io/reliable-backend](https://hunggithubuser.github.io/reliable-backend/en.html).

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a senior .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
