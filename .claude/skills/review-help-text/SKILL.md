---
name: review-help-text
description: Review AlwaysBlue's in-app help and tooltips (src/AlwaysBlue.GUI/Help/HelpContent.xaml) for unclear wording, jargon, inconsistent terms and unused keys, then propose or apply fixes. Use when the user asks to review terminology, check that menus are self-explanatory, clean up help text, or after adding UI.
---

# Review help text and terminology

Every tooltip and info page in the GUI is a `Help.*` string in
`src/AlwaysBlue.GUI/Help/HelpContent.xaml`. The file's header comment is the
glossary (app policy, catalog app, App ID, bundle, package...). A script
flags suspects; you judge them, because only a reader can tell whether a
sentence is clear.

## Prerequisites

- Windows PowerShell 5.1. No other tools.

## Scripts

- `scripts/Find-HelpTextIssues.ps1` reads every entry and reports findings
  (it never edits): Unreferenced, Jargon, Glossary, Long, Duplicate, Ending,
  ErrorCode. Word lists live in `scripts/help-terms.json`.
- `scripts/Find-HelpTextIssues.ps1 -SelfTest` checks the script itself.

## Usage

```powershell
powershell -File scripts/Find-HelpTextIssues.ps1                                   # table
powershell -File scripts/Find-HelpTextIssues.ps1 -OutFile "$env:TEMP\help.json"     # for a long review
powershell -File scripts/Find-HelpTextIssues.ps1 -Check Jargon,Glossary            # a subset
```

## Workflow

1. Run the script and read the glossary at the top of `HelpContent.xaml`.
2. For each finding, open the entry and decide: real problem, or acceptable
   (a deliberate term, a page that needs its length).
3. Also read the entries for the screens the user named, even without a
   finding: the script cannot see a vague sentence.
4. Report findings in this format, one per entry, most important first:

   | Key | Problem | Current | Suggested | Confidence |
   | --- | --- | --- | --- | --- |

   Confidence is High, Medium or Low. Group by screen when there are many.
5. Apply changes only when the user asks. Then run
   `dotnet test tests/AlwaysBlue.GUI.Tests` (help-key contract and renders)
   and re-run the script to show the count went down.

## What good help text is here

- Says what the control does and when to use it, in plain words for a
  technician; the first sentence carries the point.
- Uses the glossary's words, the same way every time.
- Names buttons exactly as they appear (`[btn:Save]` renders the button).
- Shows an AB error code only beside words that say what it means.
- A tooltip fits in a glance (about 300 characters); longer material goes in
  the view's `.Overview` page.

## Execution expectations

- Do not rename or delete a key without checking every reference
  (`HelpKeyContractTests` fails on a missing one; an unreferenced key may be
  built from parts in code).
- Do not edit `scripts/help-terms.json` to silence a finding; change it only
  when the user agrees a term is acceptable.
- Do not write new helper scripts for the review; the judgement is the work.
