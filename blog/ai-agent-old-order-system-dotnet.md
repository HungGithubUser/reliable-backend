# I put an AI in front of an old order system and broke it 10 ways (.NET)

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-25
- Updated: 2027-01-01
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html
- Summary: An AI reads 30 order emails, C# code enters them in an old system. One wrong order passed, a timeout made two. What to do after a timeout, with code and tests.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html), .NET backend engineer, available for part-time work and fixed-price reviews · 25 December 2026

I built a small .NET program that enters orders from emails into an old order system. An AI reads each email, and code decides what to enter. Then I broke it 10 ways. The emails and the old system are invented: this is my own demo, not client work.

**I gave it 30 difficult emails, three times, with one model. One order was entered wrongly: gloves without a size, ordered as size M. None was lost.**

| 30 emails | Run 1 | Run 2 | Run 3 |
|---|---|---|---|
| Entered correctly | 9 | 9 | 10 |
| Given to a person | 21 | 21 | 19 |
| **Entered wrongly** | **0** | **0** | **1** |
| Lost | 0 | 0 | 0 |

A person had to see 16 of the 30. The other 14 were orders to enter.

The other trouble had nothing to do with the AI's answers. Take one protection out of the code, and an order is entered twice after a timeout, or lost when the program is killed. Go to [all ten breaks](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html#ten-breaks) or [what to do after a timeout](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html#look-first), or [switch one check off in your browser](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html). The code is public: [ai-agent-old-order-system-dotnet on GitHub](https://github.com/HungGithubUser/ai-agent-old-order-system-dotnet).

## The AI proposes, code decides

A wholesaler gets orders as free text, in English, Dutch or German. The AI turns an email into JSON. It has no access to the order system. Ordinary C# checks the JSON and does one of two things: enter the order, or give the email to a person with the reason.

The old system is a stand-in made for this test, and I chose its faults:

- It takes text records in which every field has a fixed width.
- It cuts product codes at 8 characters.
- A quantity has no unit. "1" is a piece for one product and a box for another.
- It has no request key, so the same record sent twice becomes two orders.
- Sometimes it saves an order and never answers.
- It can say "OK" with an error behind it, and save nothing.

## One email on its way through

"Hi, can we order 24 pairs of work gloves size XL and 96 rolls of toilet paper?"

1. **Save.** The email goes into PostgreSQL. Its message ID is unique there.
2. **Read.** The AI returns a product code, a quantity and a unit for each line. It must also copy the words that it read them from: "work gloves size XL", "24", "pairs".
3. **Check.** Code looks up those words in the email. It also knows that the old system counts both products in boxes, of 12 pairs and of 48 rolls. So this is 2 boxes of each.
4. **Save the decision.** The order is stored before anything is sent.
5. **Send.** The old system gets this record:

```
H100204ML0000000010
LGLOVE-XL00002
LROLL-WC 00002
```

Saving first and sending later is the idea behind the [outbox pattern](https://hunggithubuser.github.io/reliable-backend/blog/outbox-pattern-dotnet.html).

## The wrong order passed every check

A customer wrote in Dutch: "Mogen wij 2 dozen werkhandschoenen bestellen?" That is: may we order 2 boxes of work gloves? The shop sells sizes M, L and XL, and the email names none.

In runs 1 and 2 the AI left the product code empty, and a person got the email. In run 3 it filled in `GLOVE-M`. As proof it copied "werkhandschoenen", which really is in the email. So the check passed, and 2 boxes of size M were entered.

**My code asks whether the AI's words are in the email. It never asks whether those words mean size M.**

There was also a near miss. In run 2 the AI read "fünf Eimer (12 Liter)", five buckets, as a 5-litre can of cleaner. The code stopped it by luck: after 8 characters, that cleaner's code looks the same as another one. No check saw that a bucket is not a cleaner.

The code of this article repairs neither mistake. After a repair, the same 30 emails would no longer be a fair test. So the repair was measured on 30 new ones: [4 wrong orders became 1, but 5 correct orders now go to a person](https://hunggithubuser.github.io/reliable-backend/blog/ai-order-entry-repair-measured-dotnet.html).

## 21 of 30 emails went to a person, and 16 had to

![30 order emails, each read three times by the same model. Run 1: 9 entered correctly, 21 to a person, 0 wrong. Run 2: 9 entered correctly, 21 to a person, 0 wrong. Run 3: 10 entered correctly, 19 to a person, 1 wrong. None lost.](https://hunggithubuser.github.io/reliable-backend/blog/img/ai-order-emails-30.svg)

That was runs 1 and 2. In run 3 it was 19, of which 15 had to. I chose difficult emails, so this says nothing about a normal mailbox. A product that does not exist, a cancellation, or 500 boxes where 20 is the usual limit: a person should see those.

The other 4 or 5 in each run were orders that the program should have entered. Somebody now has to type them in. Two went to a person every time. One said "a dozen", which my code does not read as 12. The other had its order inside a forwarded email, a part my code ignores.

So this version left most of these 30 emails to people. If you build something like it, count this number too.

## Ten ways I broke it

I forced each break in every run, with its protection in the code and then without it. Breaks 1 to 5, 9 and 10 ran 50 times each way, and 6 to 8 ran 3 times. The result was the same in every run, with one exception: without the lock, two copies of the program gave two orders in 49 of 50 runs. This shows what a protection does, not how often you will need it.

![An order email goes through five steps: email arrives, AI reads it, code checks it, program sends it, old system saves it. Ten forced breaks. Without protection: 11 orders for one email, crashes, endless waiting, a wrong product, lost orders and double orders. With protection: one order, or a person gets the email.](https://hunggithubuser.github.io/reliable-backend/blog/img/2-one-order-ten-breaks-tall.png)

The ten breaks, at the step where each one happens. Own test, 25 December 2026.

| What I did | Without the protection | With it | The protection |
|---|---|---|---|
| 1\. Same email 11 times, 10 of them at once | **11 orders** | 1 order | Unique message ID |
| 2\. Old system saves the order, then times out | **2 orders** | 1 order | Look first, then send |
| 3\. Program killed before sending | **Order lost** | 1 order | Mark it entered only after the reply |
| 4\. Program killed after the old system saved | **2 orders** | 1 order | Look first, then send |
| 5\. Two copies of the program at once | **2 orders** | 1 order | A PostgreSQL lock: one works, the other waits |
| 6\. AI is down | Program crashes | A person gets the email | Three tries, then a person |
| 7\. AI is too slow | Program keeps waiting | A person gets the email | A time limit |
| 8\. AI returns broken JSON | Program crashes | A person gets the email | Three tries, then a person |
| 9\. Old system says OK with an error inside | **Order lost**, marked as entered | A person gets the email | Read the whole answer |
| 10\. Two product codes the same after 8 characters | **Wrong product** | A person gets the email | Stop if the code is not unique |

Only 6, 7 and 8 are about the AI. The first one is a known problem with messages too: [idempotent consumers in .NET](https://hunggithubuser.github.io/reliable-backend/blog/idempotent-consumers-dotnet.html) covers it.

## After a timeout, look before you send again

[Watch the video (MP4, 58 seconds, no sound)](https://hunggithubuser.github.io/reliable-backend/blog/video/answer-lost-landscape.mp4)

58 seconds, no sound. The old system saves the order, but its answer gets lost. Without the protection, the program sends the order again: two orders. With it, the program looks first: one order.

A timeout does not tell you whether the order was saved. Sending again is a guess, and so is giving up. This old system has no request key, but it can list a customer's orders with our reference. So the program marks an order as "sending" before the first try. If it finds that mark later, it looks first:

| Step | Send again at once | Look first |
|---|---|---|
| 1\. First try | The old system saves the order. Its answer is lost | The same |
| 2\. The program | Sends the same record again | Asks for the customer's order with our reference |
| 3\. The old system | Saves it as a new order | Returns the number of the first order |
| **Result** | **2 orders** | **1 order** |

```
// "sending" means that we tried before and do not know how it ended. The old system has no request key, so look first.
var number = order.Status == "sending" ? await oldSystem.FindAsync(order.Customer, order.Reference, stop) : null;
if (number is null)
{
    await database.SetStatusAsync(order, "sending");
    number = await oldSystem.SendAsync(OldSystemClient.Record(order.Customer, order.Reference, order.Lines), stop);
}
await database.SetEnteredAsync(order, number);
```

If the look-up gets no answer either, the order stays "sending" and the program looks again later.

Without looking first, a timeout after saving gave two orders in 50 of 50 forced runs. Be careful with automatic retries here: [.NET's standard resilience handler](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html) also retries a POST by default. In my test, one call to a slow server made three orders.

## "OK" is not enough

My old system can answer `OK 000000 ERROR 17 NOT SAVED`. A check on the first word accepts that. So does this pattern if you leave out the `$` at the end, and that one character is all I removed for break 9:

```
// "OK" alone is not enough: this system can say OK and put an error behind it.
var entered = Regex.Match(answer.Trim(), "^OK ([0-9]{6})$");
return entered.Success ? entered.Groups[1].Value : throw new Refused(answer.Trim());
```

## Four checks helped, four changed nothing

I removed ten checks, one at a time, and counted the same saved answers again. With all ten in place there was one wrong order, in run 3. Four clearly earned their place:

| Check removed | Wrong orders in run 1, 2, 3 |
|---|---|
| Is "box" or "piece" really in the email? | 3, 3, 3 |
| Does the customer ask for something else too? | 2, 2, 3 |
| Do the pieces fill whole boxes? | 1, 1, 2 |
| Is the quantity unusually large? | 1, 1, 2 |
| None removed | 0, 0, 1 |

Four others changed nothing in these readings. One asks whether the AI called the email a plain order. The other three compare the AI's words and quantity with the email. This is the first of them:

```
// The model must show where it read things. Words that are not in the new part of the email do not count.
if (!Contains(text, line.ProductWords)) return (null, $"{name}: \"{line.ProductWords}\" is not in the new part of the email.");
```

Each has its own small test that fails without it, so they do stop the mistake they are written for. These 30 emails just never needed them. For the last two of the ten, the check on the sender and the check for an unknown product, this count says nothing useful.

## Limits

- 30 invented emails, one model (`claude-haiku-5-5`, low effort, 25 December 2026), three runs, no real users. Another model or another day gives other numbers. Don't read an error rate into one wrong order.
- I made the emails, the right answers and the code with AI tools. The emails and answers were fixed before the first run, but they were known when the checks were made.
- Looking once is not enough if the old system can still save the order later: long after the timeout, or after the program lost its database connection and a second copy took over.
- The checks do not see two quantities that are swapped, a product that is left out, or "2 dozen" read as 2 boxes. That did not happen in these readings, but it can.
- Before publishing, a second review of this code found that an order refused by the old system could disappear if the database connection broke at that moment. That is repaired. Test your refusals too.
- The program trusts the sender's address. The same order in a second, new email becomes a second order.
- Two emails contained instructions for the AI. It did not follow them, but two emails prove little.

## Break it yourself

Nothing installed? [Try nine of the emails in your browser and switch one check off](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html).

You need Docker and the .NET 10 SDK, but no AI key: the model's answers are saved in the repo. Get the code from [ai-agent-old-order-system-dotnet on GitHub](https://github.com/HungGithubUser/ai-agent-old-order-system-dotnet). This runs each break three times and counts the results again, in about two minutes:

```
dotnet test
```

To see a test fail, take one protection out (in bash):

```
bash remove-protection.sh look-first
dotnet test
git checkout src
```

If you have an AI feature that writes to another system, start with break 2. Let the other system save, drop its answer, and count the orders.

* * *

**Does your code write to another system too?** Send me the one file that does it, in .NET or TypeScript. Within 3 working days you get a short written reply with the failure cases I see in it. Free, up to 4 a month. Send only code you may share, without names and secrets.

[Email me the file](mailto:hungduong150698@gmail.com?subject=Free%20first%20look%20at%20one%20file&body=Hi%20Hung%2C%0A%0AI%20attach%20the%20file%20that%20calls%20the%20other%20system.%20I%20may%20share%20it%2C%20and%20it%20has%20no%20names%20or%20secrets.%0AWhat%20the%20code%20does%3A%20%0AWhich%20system%20it%20writes%20to%3A%20%0AMay%20AI%20tools%20be%20used%20on%20this%20code%3F%20%28yes%20%2F%20no%29%3A%20%0A) · [See an example reply](https://hunggithubuser.github.io/reliable-backend/sample-first-look.html)

Do you want the whole connection checked? [What I look at and what it costs](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html).

Written with AI tools. Test results come from code that was actually run.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
