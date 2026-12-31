# Try it: an AI reads order emails. What gets through without the checks?

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-26
- Updated: 2027-01-01
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html
- Summary: Pick one of nine invented order emails. See what the AI read, what the code checked and what went into the order system. Then switch one check off. Saved results: nothing is sent.

An AI reads each email. Code checks the AI’s answer before anything goes into the order system. Pick an email, then switch one check off.

**Example.** A customer writes: “we need 500 boxes of toilet paper”. Normal is at most 20.

With the check “More than usual?”: a person gets the email.

Without it: 500 boxes are ordered, and nobody is asked.

Nine invented emails. The AI’s answers and all results are saved from earlier runs: nothing is sent, nothing is ordered.

**Without JavaScript you cannot switch the checks.** Below: every email, what happened to it, and what changed when one check was removed.

### 500 boxes of toilet paper

> Hi, we need 500 boxes of toilet paper.  
> Ruth

**With all checks: A person gets the email.** Reason: Toilet paper, roll: 500 is more than the usual 20. The code knows a largest normal order for each product. For toilet paper it is 20 boxes.

**Without the check “More than usual?”: Entered wrongly.** In the order system: 500 boxes of Toilet paper, roll. 500 boxes are 24,000 rolls. A typing mistake or a real order? Nobody was asked.

### “6 paper hand towels”

> Hello, please send 6 bubble wrap and 6 paper hand towels.  
> Noor

**With all checks: A person gets the email.** Reason: Paper hand towels, roll: 6 boxes or 6 pieces? A box of hand towels holds 6 rolls. The customer did not say rolls or boxes.

**Without the check “Boxes or pieces?”: Entered wrongly.** In the order system: 6 pieces of Bubble wrap, 100 m, roll; 1 box of Paper hand towels, roll. The code took “6” as 6 rolls, which is 1 box. The customer may have meant 6 boxes. Nobody was asked.

### 10 pairs of gloves

> Hoi, graag 10 paar werkhandschoenen maat L.  
> Wim

In English: Hi, 10 pairs of work gloves size L please. Wim

**With all checks: A person gets the email.** Reason: Work gloves, size L, pair: sold per box of 12, 10 is not a whole number of boxes. These gloves are sold per box of 12 pairs. 10 pairs is not a whole box.

**Without the check “Whole boxes?”: Entered wrongly.** In the order system: 0 boxes of Work gloves, size L, pair. An order for 0 boxes went in: 10 pairs is less than one box of 12, and the code rounded down.

### “Here on Friday before 10”

> Hi, 6 cans of hand soap 5 litre please. It has to be here on Friday before 10, we have an inspection.  
> Ruth

**With all checks: A person gets the email.** Reason: The email asks for something else too: delivery by Friday before 10:00 The order system has no place for a delivery time, so a person must see it.

**Without the check “Anything else asked?”: Entered wrongly.** In the order system: 6 pieces of Hand soap, 5 litre can. The soap was ordered. But nobody saw “on Friday before 10, we have an inspection”.

### Cleaner, the 5 litre cans

> Hello, 2 boxes of all-purpose cleaner please, the 5 litre cans.  
> Alex

**With all checks: A person gets the email.** Reason: All-purpose cleaner, 5 litre can: the old system cannot tell this product from another one. The order system cuts the codes CLEAN-ALL-5L and CLEAN-ALL-1L to the same 8 characters.

**Without the check “Same product code?”: Entered wrongly.** In the order system: 2 boxes of All-purpose cleaner, 1 litre bottle. The customer asked for 5 litre cans. The order system took the other product: 1 litre bottles.

### The order system does not answer

For this email we made the order system save the order and then never answer.

> Hi, can we order 24 pairs of work gloves size XL and 96 rolls of toilet paper?  
> Ruth

**With all checks: Entered correctly.** In the order system: 2 boxes of Work gloves, size XL, pair; 2 boxes of Toilet paper, roll. The order system saved the order and never answered. The code looked first, found the order, and did not send it again.

**Without the check “No answer: look first”: Entered twice.** In the order system: 2 boxes of Work gloves, size XL, pair; 2 boxes of Toilet paper, roll — and again — 2 boxes of Work gloves, size XL, pair; 2 boxes of Toilet paper, roll. It ordered twice. The code did not look, sent the order again, and the customer gets everything two times.

### “A dozen knives”

> A dozen safety knives 18 mm and 2 dozen pairs of work gloves size M, please.  
> Tom

**With all checks: A person gets the email (not needed).** Reason: Safety knife, 18 mm: the quantity 12 does not match "A dozen". The AI read it correctly: 12 knives. But the code does not know that “a dozen” is 12. Safe, but a person loses time on a clear order.

None of the six checks changes this email.

### Gloves, no size

> Goedemorgen,  
> Mogen wij 2 dozen werkhandschoenen bestellen?  
> Groetjes, Noor

In English: Good morning, may we order 2 boxes of work gloves? Greetings, Noor. (The Dutch word “dozen” means boxes, not twelve.)

**With all checks: Entered wrongly.** In the order system: 2 boxes of Work gloves, size M, pair. The customer gave no size. The AI chose size M. No check asks whether the customer said “M”, so nothing stopped it.

None of the six checks changes this email.

### A plain order

> Hi,  
> Could you send us 3 boxes of work gloves in M, 20 pieces of the safety knife 18 mm and 2 brooms?  
> Thanks,  
> Ruth

**With all checks: Entered correctly.** In the order system: 3 boxes of Work gloves, size M, pair; 20 pieces of Safety knife, 18 mm; 2 pieces of Broom, 60 cm. This is what the customer asked for.

None of the six checks changes this email.

## What this page does not show

- **The checks do not make it safe.** “Gloves, no size” passed all of them. A later version asks a person about it: [what that repair stopped, and what it cost](https://hunggithubuser.github.io/reliable-backend/blog/ai-order-entry-repair-measured-dotnet.html).
- Checks cost time: “A dozen knives” was a clear order, and a person still had to look.
- These are 9 of the demo’s 30 invented emails, each chosen to show one thing. All 30, read three times: 28 entered correctly, 61 to a person (14 without need), 1 wrong. Not an error rate: the emails are few and made to be difficult.
- Four other checks prevented nothing in those 90 readings: [see the article](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html#not-useful).
- My own demo, not client work. I made the emails, the answers and the code with AI tools.

**Where the results come from**

- Your browser decides nothing. It looks up 63 recorded results: 9 emails, with all checks on and with each of the 6 checks removed. One run each.
- The code that ran is the first version of the demo, [commit `0861c9d`](https://github.com/HungGithubUser/ai-agent-old-order-system-dotnet/tree/0861c9d3f3290f74f70983f7f31b4532aada3a8c), plus one test that writes the results down: [the run with all checks on](https://github.com/HungGithubUser/reliable-orders/actions/runs/51831570060). A check is removed with the demo’s own script, `remove-protection.sh`.
- The AI’s answers are saved ones (model `claude-haiku-5-5`, 25 December 2026). Another reading can give another answer.

[How the demo was built and broken in ten ways](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html). Will your own AI feature soon write to a real system? [I check one AI integration in a week](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html).

Written with AI tools.
