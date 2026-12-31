# 4 wrong AI orders became 1, and the repair still failed my own rule

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ai-order-entry-repair-measured-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2027-01-01
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ai-order-entry-repair-measured-dotnet.html
- Summary: Same 90 AI answers, old and new C# code: 4 wrong orders became 1, but 5 of 36 correct orders now go to a person. The limit was 1 in 10. Code and counts.

Duong Quang Hung · 1 January 2027

A customer writes: "4 buckets of 30 litres, please." The shop sells one bucket, and it holds 12 litres. The AI picked that bucket, my C# code checked it, and the wrong order went into the old order system. This happened with my repair already in place.

**The repair did help: in 90 AI answers, wrong orders went from 4 to 1. But 5 of the 36 orders that the old code entered correctly now go to a person, and before the test I had allowed at most 1 in 10. So by my own rule it failed.** I would still switch it on. Here is the sum behind that.

The order emails and the shop are invented; the code and the counts are real. In [the first test](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html) the demo had entered work gloves in size M for a customer who named no size. This is the test of the repair for that, on 30 new emails.

![The repair stopped 3 of 4 wrong orders, and also 5 of 36 correct ones. The limit was 1 in 10, so at most 3 of 36. The stopped orders go to a person.](https://hunggithubuser.github.io/reliable-backend/blog/img/ai-order-repair-tall.png)

One square is one order in one reading. Own test, 25 December 2026.

| 30 new emails, read 3 times | Old code | New code |
|---|---|---|
| Entered correctly | 36 | 31 |
| Given to a person | 50 | 58 |
| of these, not needed | 15 | 20 |
| **Entered wrongly** | **4** | **1** |
| Lost | 0 | 0 |

**58 of 90 go to a person. So what is the AI for?** Many of these emails were made difficult on purpose: they leave out a size, a colour or a length. For 38 of the 58, a person had to look anyway, because the customer had left something open. The other 20 are the price of being careful. These 30 emails show what goes wrong; they can't tell you how much work the AI would save on your normal emails.

One model read each email three times, and the old and the new code got the same 90 answers. The code is public: [folder v2 on GitHub](https://github.com/HungGithubUser/ai-agent-old-order-system-dotnet/tree/main/v2).

## Should you pay for a repair like this?

That is a decision for the owner, not for the programmer. It needs four numbers:

| Your number | How to get it |
|---|---|
| **A.** Wrong orders that the repair stops | Run old and new code on the same emails (here: 3) |
| **B.** Minutes to put one wrong order right | Calls, return, second delivery; other costs turned into minutes |
| **C.** Extra emails for a person | From the same run (here: 8, 5 correct orders and 3 wrong ones) |
| **D.** Minutes for a person to handle one email | Time it for a day |

**The repair pays if A × B is more than C × D.**

Example with my counts: at 5 minutes for one email, the repair costs 8 × 5 = 40 minutes and stops 3 wrong orders. It pays if one wrong order costs more than about 13 minutes. These emails leave out choices on purpose, so use your own counts.

I would switch the repair on, because I expect a wrong delivery to cost far more than a question to the customer. That is my guess, not a measurement. I would still write "failed" in the report. If the limit moves afterwards, the next rule is worth nothing.

Not a programmer? You can stop here, and ask your supplier for A and C. The rest shows how I tested it.

## The rule for success came before the result

If you choose the limit after you see the result, you always pass. So [the rule](https://github.com/HungGithubUser/reliable-orders/blob/07dbfa6b7d7164cda357853f9bfc17f910c55627/lab/FreezeTests.cs) and [the emails with their right answers](https://github.com/HungGithubUser/reliable-orders/blob/07dbfa6b7d7164cda357853f9bfc17f910c55627/lab/emails/test-2.json) came first ([public at 15:06 UTC](https://github.com/HungGithubUser/reliable-orders/actions/runs/51804444732)), then [the repair](https://github.com/HungGithubUser/reliable-orders/blob/025bc7d3afa29dc9e46ea50dd02ec9cf056eb503/lab/src/Worker/Checks.cs) ([15:10](https://github.com/HungGithubUser/reliable-orders/actions/runs/51804955702)), and only then the first question to the AI (15:13). I knew what I wanted to repair when I wrote the emails. I did not know what the AI would answer. The new code had to do all of this:

- enter fewer wrong orders than the old code;
- enter no wrong order with a choice that the customer did not name;
- make no wrong order that the old code did not make too;
- lose nothing and enter nothing twice;
- give a person at most 1 in 10 of the orders that the old code entered correctly.

It passed the first four and failed the last. Without that last line, code that sends every email to a person would win.

## The wrong order that is left: "4 emmers van 30 liter"

These are the buckets from the start. The customer wrote in Dutch: "Hoi, graag 4 emmers van 30 liter." The shop's waste bin does hold 30 litres, so a person should ask which one they want.

In two readings the AI left the product open, and a person got the email. In the other one it chose the 12-litre bucket and copied only "emmers". That word is in the email, and there is only one kind of bucket. So every check passed, and 4 buckets were entered.

**My code checked only the words that the AI copied.** The email also said "30 liter", and the AI left that out. So the next check is clear: if the email names a measure that no order line uses, a person gets it. I haven't built or tested that yet, and it needs new emails again.

## The 5 correct orders that are now stopped

They come from two emails:

- **"10 rolls of bin bags, sixty litres"**, in all three readings. The AI understood it. The code knows number words only up to twelve, so for the code no volume was named.
- **"The same gloves again please, 2 boxes"**, in two readings. The AI took size M from the older order, quoted below the new text, but the words it copied were "the same gloves". They name no size.

You could say a person should ask about those gloves too. My answer list from before the test says "enter it", so it counts as a mistake.

## After a repair, test with new examples

On the first 30 emails, only the wrong gloves order changes: a person gets it now. That looks perfect, but the repair was made for that order. Only the new emails showed the 5 stopped orders and the buckets.

If you repair an AI feature:

1. Write down what success is, with a limit for the harm that the repair may do.
2. Make new examples, with the right answers, before the repair.
3. Give the same saved AI answers to the old and the new code. Then every difference comes from your code.
4. Take each new check out once and count again.

These 30 emails are now used up too: teaching the code "sixty" needs new ones.

## For programmers: how the repair works

For each product, the AI must copy the words that it read in the email. The old code only checked that those words were really there. The new code also reads what they say:

```
// Some products differ only in a choice: size, colour, length, strength. Then the customer must have named it. We never accept a choice of the model.
var family = products.Where(p => Family(p) == Family(product)).ToList();
var named = choices.In(line.ProductWords ?? "");
if (named.FirstOrDefault(n => n.IsMeasure && !family.Any(p => _choicesOf[p.Code].Contains(n))) is { } unknown) return (null, $"{name}: the customer writes {unknown.Text}.");
if (family.Any(other => other != product && !named.Any(n => IsOnlyIn(n, product, other)))) return (null, $"{name}: \"{line.ProductWords}\" does not say which one. There are {family.Count} kinds.");
```

A family is all products with the same name before the first comma, such as work gloves in size M, L and XL. `IsOnlyIn` is true if a choice fits this product and not the other one. "Work gloves" alone does not rule out L or XL, so a person gets the email. The choices come from the product list and a small word list in three languages. The prompt did not change.

This stopped three wrong orders: rope without a length, dust masks without a strength, and bin bags without a volume.

## Limits

- 30 invented emails, one model (`claude-haiku-5-5`, low effort, 25 December 2026), three readings, no real users. 4, 1 and 5 are small numbers, and the 5 come from two emails: don't read an error rate into them.
- I made the emails, the right answers and the repair with AI tools, and the 30 emails were known when the repair was made.
- You can't compare these counts with the first test: other emails, and 8 products more.
- The repair has a second check (`IsMeasure`): a measure that no product of the family has goes to a person. In all 180 answers so far it changed nothing, so nothing shows yet that it is useful.
- The new checks can only refuse an order, so nothing became newly wrong.
- Still no check for swapped quantities, a missing product, or an English "dozen" read as a box.

## Count it yourself

You need Docker and the .NET 10 SDK, but no AI key: the answers are saved in the repo. Get the code, then run the tests in the folder `v2`:

```
git clone https://github.com/HungGithubUser/ai-agent-old-order-system-dotnet
cd ai-agent-old-order-system-dotnet/v2
dotnet test --logger "console;verbosity=detailed"
```

Look for the three lines with `COUNTS test-2-run`, one for each reading. Entered wrongly: 0, 1 and 0. Now take the repair out (in bash). Tests must fail, and the same three lines show 2, 2 and 0:

```
bash remove-protection.sh named-choice
dotnet test --logger "console;verbosity=detailed"
git checkout src
```

* * *

I check this kind of code for a fixed price: [what I look at and what it costs](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
