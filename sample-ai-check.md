# Sample report: check of one AI integration in TypeScript

Markdown version of https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html (cite that URL).

- Canonical URL: https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html
- Summary: A sample report on an invented TypeScript service, made with AI tools: an AI assistant books technician visits in an older system. Eight findings, each with a test, a smallest fix and hours.

An assistant books technician visits in an older planning system. This is the kind of report you get from the one-week, €450 check. Here every finding has a test. In yours, the serious ones have a test where your setup allows it, otherwise a step-by-step scenario.

**This is not client work, and not a real company.** The service is an invented example, made as a sample and then checked. AI tools wrote the service, the stand-in for the planning system, the tests, the fixes and this report. No AI model was called in the tests: the assistant's answers are invented. So the report shows what this code does when something goes wrong, not how often it goes wrong.

## 1. Summary for whoever decides

**Do not let this assistant book on its own yet.** One lost answer and a second try are enough to send two technicians, and a refused visit is confirmed to the customer. Fix the three High findings first: 11 hours, €440 at my rate. All eight take about 24 hours, €960.

| # | What can go wrong for the business | Severity | Work |
|---|---|---|---|
| [F1](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f1) | **Two technicians for one repair.** The planning system saves the visit, but its answer gets lost. The assistant tries again. | High | 6 h |
| [F2](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f2) | **Two technicians, without any fault in the planning system.** The AI service fails just after the booking, or the customer writes again while the first booking is running. | High | 3 h |
| [F3](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f3) | **The customer waits for nobody.** The planning system refuses the visit, and the customer hears that it is booked. | High | 2 h |
| [F4](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f4) | **The customer never gets an answer.** If the service stops halfway, the visit exists but the conversation stays stuck. | Medium | 6 h |
| [F5](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f5) | **The technician cannot get in.** The planning system cuts a long note, and the gate code at the end is gone. | Medium | 2 h |
| [F6](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f6) | **The assistant says "booked" when it is not.** Nothing in the code corrects a wrong sentence from the AI. | Medium | 3 h |
| [F7](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f7) | **A visit one day too early.** Just after midnight, "tomorrow" becomes today. | Low | 1 h |
| [F8](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f8) | **One customer never gets an answer.** If two customers' messages carry the same id, the second message is refused every time. | Low | 1 h |

**High:** an ordinary event, such as a slow answer or a refused visit, creates a wrong visit or a false confirmation. **Medium:** it needs a crash, a long note or a wrong sentence from the AI. **Low:** only possible for an hour or two each night, or only if the chat widget numbers its messages in a certain way.

### What to do first

| When | What | Hours | At €40/hour |
|---|---|---|---|
| Before it goes live | F3, F1, then F2. Until then, let the assistant propose the visit and a person book it. | 11 | €440 |
| Same sprint | F4, F5 and F6 | 11 | €440 |
| Later | F7 and F8 | 2 | €80 |
| **Total** | 3 days of 8 hours | **24** | **€960** |

Your own team can do the work from section 4. The hours are estimates. They include tests, review and trying the change against the real planning system.

## 2. Scope and method

- **System:** TypeScript on Node.js 24, Fastify 5, zod 4, PostgreSQL 17. 313 lines of TypeScript and a database schema of 34 lines. A customer chats, the AI calls the tool `book_visit`, and the code books the visit over HTTP.
- **In scope:** everything between the AI's answer and the saved visit: the tool, the call to the planning system, the bookings table and the answer to the customer.
- **Out of scope:** security, load, infrastructure, and how often a model chooses the right day.
- **Method:** follow one booking and ask at each step: what if this is slow, down, repeated or wrong? Each suspicion became a test that forces the situation. What no test proved is not a finding.
- **Counts:** every test ran 50 times on the code as it was, 50 times with its own smallest fix, and 50 times with all fixes together. This was [one run on GitHub's machines](https://github.com/HungGithubUser/reliable-orders/actions/runs/51830571623) on 25 December 2026, from a clean copy of the code: ten machines, one for each version of the code. The situation is forced each time, so "50 of 50" says that the result is certain once it happens, not that it happens often.

### Results

| Situation | Wrong before | Wrong with its fix | Wrong with all fixes |
|---|---|---|---|
| [F1a](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f1) the answer is lost, the assistant tries again | 50 of 50 | 0 of 50 | 0 of 50 |
| [F1b](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f1) the answer is lost and a look-up gets no answer either | 50 of 50 | 0 of 50 | 0 of 50 |
| [F1c](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f1) the answer is lost, the customer asks again in the next message | 50 of 50 | 0 of 50 | 0 of 50 |
| [F1d](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f1) the answer starts with 200, but its body never arrives | 50 of 50 | 0 of 50 | 0 of 50 |
| [F1e](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f1) the visit is saved, but the answer is a page that is not JSON | 50 of 50 | 0 of 50 | 0 of 50 |
| [F1f](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f1) the answer is lost, and the look-up calls the visit number "number" | 50 of 50 | 0 of 50 | 0 of 50 |
| [F2a](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f2) the model fails after the booking, the widget sends the message again | 50 of 50 | 0 of 50 | 0 of 50 |
| [F2b](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f2) a second message arrives while the first one is still being booked | 50 of 50 | 0 of 50 | 0 of 50 |
| [F3](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f3) the planning system refuses with an error inside a 200 answer | 50 of 50 | 0 of 50 | 0 of 50 |
| [F4](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f4) the service is killed after the planning system saved the visit | 50 of 50 | 0 of 50 | 0 of 50 |
| [F4b](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f4) the same, while the look-up of an older open booking is refused | 50 of 50 | 0 of 50 | 0 of 50 |
| [F5](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f5) the planning system cuts a long note | 50 of 50 | 0 of 50 | 0 of 50 |
| [F6](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f6) the booking fails, but the assistant writes that it worked | 50 of 50 | 0 of 50 | 0 of 50 |
| [F6b](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f6) a first visit is booked, a later one fails, the assistant writes that both worked | 50 of 50 | 0 of 50 | 0 of 50 |
| [F6c](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f6) two visits in one answer, one fails, the assistant writes that both worked | 50 of 50 | 0 of 50 | 0 of 50 |
| [F7](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f7) the customer writes "tomorrow" at 00:30 in Amsterdam | 50 of 50 | 0 of 50 | 0 of 50 |
| [F7b](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f7) the same at 00:30 on 1 January | 50 of 50 | 0 of 50 | 0 of 50 |
| [F7c](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f7) the same in the night when the clocks go forward | 50 of 50 | 0 of 50 | 0 of 50 |
| [F7d](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f7) the same in the night when the clocks go back | 50 of 50 | 0 of 50 | 0 of 50 |
| [F8](https://hunggithubuser.github.io/reliable-backend/sample-ai-check.html#f8) two customers send a message with the same id | 50 of 50 | 0 of 50 | 0 of 50 |

With all fixes together there is one more test: nobody knows whether the visit was saved, and the customer must not read a yes or a no. It was right in 50 of 50 runs. With one fix alone, the tests of the other seven findings stayed wrong in 50 of 50 runs, with one exception: the fix for F2 alone also stops the second booking in F1d and F1e.

### Run the evidence yourself

You need Git, Node.js 24 and an empty PostgreSQL 17 database: the tests delete and create their tables. The code, the tests and the fixes are in [a separate branch](https://github.com/HungGithubUser/reliable-orders/tree/d5850430ed0d929a71a3a92f445703195f6fd3f5) of my sample repository:

```
git clone -b sample-ai-check https://github.com/HungGithubUser/reliable-orders.git
cd reliable-orders/service
npm ci
export DATABASE_URL=postgres://postgres:postgres@localhost:5432/postgres
RUNS=50 LOG_LEVEL=silent npm test
```

Tests F1 to F8 fail on the code as it was, and the nine tests of section 3 pass. This took about 10 minutes on GitHub's machine. To see F1 pass, run `patch -p1 < ../fixes/F1.patch` and test again; undo it with `patch -R -p1 < ../fixes/F1.patch`. `all.patch` has all eight together; for its extra test, copy `../fixes/all.test.ts` to `test/`.

## 3. What is already good

Each of these has a test too. Nothing went wrong in 50 runs on the code as it was, nor in 50 runs with each fix and with all fixes:

- The assistant cannot book for another customer. The customer comes from the signed-in session, not from the AI, and the appliance must belong to that customer.
- A wrong part of the day is refused before anything is sent to the planning system.
- So is a day that does not exist, such as 30 February.
- So is a day in the past.
- The same message sent 10 times at once gives one visit.
- If the planning system is down before it saves anything, nothing is recorded as booked.
- If the AI service fails before a booking, sending the message again works.
- An assistant that keeps calling tools stops after six rounds, and a colleague gets the conversation.
- Two appliances in one answer give two visits, one for each.

From reading the code: the booking is written down before the planning system is called, with a reference that is sent along. The fixes for F1 and F4 are small because of that.

## 4. Findings, for whoever fixes them

### F1. A lost answer gives two visits High

**Where**

[`bookVisit.ts` lines 40–51](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/bookVisit.ts), [`planningClient.ts` lines 32–41](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/planningClient.ts)

**What**

The code rightly does not repeat the request itself. But after a timeout it marks the booking `failed` and tells the AI that the visit could not be booked. That is not known: the planning system may have saved it. The AI, or the customer in the next message, simply asks for the booking again.

**Impact**

Two visits in the planning system, and the customer hears that there may be none.

**Evidence**

The stand-in saves the visit and never answers. Six variants: the assistant tries again (F1a); the same, while a look-up gets no answer either (F1b); the customer asks again (F1c); the answer starts with 200, but its body never arrives (F1d); the answer is a page that is not JSON (F1e); the look-up calls the visit number by another name (F1f). In the tests the assistant is told to try again. How often a real model does that was not measured.

```
F1a the answer is lost, the assistant tries again: wrong in 50 of 50 runs:
2 visits in the planning system, customer told: "I could not confirm the visit."
```

**Fix**

Treat "no answer" as a third result, next to booked and failed. Look the visit up by its reference. If it is there, the booking succeeded. If not, set the status to `unknown`, give it to a colleague, and refuse new bookings for that appliance until the colleague has set the right status. A 200 answer that cannot be read counts as "no answer" too, and the answer of the look-up is checked in the same way as in F3. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F1.patch)

```
const found = await deps.planning.findVisit(visit.reference).catch(() => null);
if (!found) throw error; // it may still be saved later
return found;
```

**Depends on**

The planning system must be able to find a visit by our reference. The stand-in can. If yours cannot, every lost answer goes to a colleague.

**Effort**

6 hours, including a simple way for the colleague to set the status, which the smallest fix does not have.

### F2. The same visit can be booked twice High

**Where**

[`assistant.ts` lines 35–43](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/assistant.ts), [`schema.sql`](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/schema.sql), table `bookings`

**What**

Repeated messages are recognised by their id, but nothing recognises a repeated *booking*. When the AI service fails after the visit was booked, the code releases the message so that it can be sent again, and everything starts from the beginning. A second message with a new id, sent while the first is still running, does the same.

**Impact**

Two visits for the same appliance, day and part of the day. Our own table shows both as booked.

**Evidence**

```
F2a the model fails after the booking, the widget sends the message again:
wrong in 50 of 50 runs: 2 visits in the planning system
F2b a second message arrives while the first one is still being booked:
wrong in 50 of 50 runs: 2 visits in the planning system
```

**Fix**

Let the database refuse it, and answer with the booking that already exists. Remove existing doubles first, or the index cannot be created. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F2.patch)

```
create unique index one_live_booking
  on bookings (customer_id, appliance_id, visit_date, time_window)
  where status <> 'failed';
```

**Depends on**

F4. After a crash a booking stays `requested`. With this rule alone, the same visit is then refused as "already being booked" until somebody sets the status. The clean-up of F4 does that.

**Not covered**

If the AI chooses another day or part of the day the second time, it is a different visit to this rule. One open visit per appliance is stricter. Whether that suits you is a business decision.

**Effort**

3 hours.

### F3. A refusal is confirmed as a booking High

**Where**

[`planningClient.ts` line 29](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/planningClient.ts)

**What**

The planning system answers 200 also when it refuses, with `"status": "ERROR"` inside. The code checks only the HTTP status and then writes `as PlannedVisit`. That is a promise to the compiler and checks nothing when the program runs. The visit number is `undefined`, and PostgreSQL stores it as empty.

**Impact**

The customer stays home for a visit that nobody planned. Our own table says `booked`, so nobody sees it.

**Evidence**

```
F3 the planning system refuses with an error inside a 200 answer: wrong in 50 of 50 runs:
0 visits in the planning system, our status "booked" with number null,
customer told: "Your visit is booked."
```

**Fix**

Check the answer with zod, as the code already does for the AI's input. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F3.patch)

```
const createAnswer = z.discriminatedUnion('status', [
  z.object({ status: z.literal('OK'), visitNumber: z.string().min(1) }),
  z.object({ status: z.literal('ERROR'), code: z.string(), message: z.string() }),
]);
```

**Not covered**

With this fix alone, a 200 answer that cannot be read counts as a refusal, although the visit may be saved. With the fix for F1 it counts as "not known", and the visit is looked up. The look-up that the fixes for F1 and F4 add checks its answer in the same way (situation F1f).

**Effort**

2 hours. Also look for bookings that are `booked` without a number.

### F4. After a crash the conversation stays stuck Medium

**Where**

[`assistant.ts` lines 29–33 and 46–53](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/assistant.ts). [`main.ts`](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/main.ts) has nothing that finishes old work

**What**

A message is claimed before the work starts. If the process is killed after that, no code releases the claim. Every time the widget sends the message again, it gets 409, "in progress".

**Impact**

The visit exists, but our table says `requested` and the customer hears nothing.

**Evidence**

The test runs the service as its own process, kills it (SIGKILL) after the visit was saved, starts it again and keeps sending the message for 4 seconds. That nothing would release it later is from reading the code. F4b is the same, while the planning system refuses the look-up of an older open booking.

```
F4 the service is killed after the planning system saved the visit: wrong in 50 of 50 runs:
1 visit in the planning system, our status "requested",
the customer's message still answered with 409 4 seconds after the restart
```

**Fix**

Once a minute, look up bookings that have been `requested` for more than 10 minutes by their reference, set the right status and answer the waiting message. A waiting message without a booked visit is released, so that it can be sent again, unless its booking is still open. A booking that cannot be looked up waits for the next round and is logged; the others go on (F4b). The test uses half a second instead of 10 minutes. The time must be longer than the slowest handling of one whole message, which can be six rounds with the AI: a message that is still being handled after that time is released too. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F4.patch)

**Not covered**

A booking whose look-up fails every time stays open, and its message with it. Give such a booking to a colleague after some rounds.

**Effort**

6 hours.

### F5. A long note loses its end Medium

**Where**

[`bookVisit.ts` line 11](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/bookVisit.ts)

**What**

The tool lets the AI write 500 characters. The planning system keeps 40 and says nothing about the rest.

**Impact**

The technician misses how to get in, while the customer hears that it was passed on.

**Evidence**

```
F5 the planning system cuts a long note: wrong in 50 of 50 runs:
the technician sees "Washing machine does not drain and leave",
customer told: "Your visit is booked, the technician has your gate code."
```

**Fix**

Give the tool the real limit: `z.string().max(40)`, and ask for access first, then the fault. The AI gets an error for a longer note and must write a shorter one. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F5.patch)

**Not covered**

The AI can still leave out the gate code when it shortens. A separate field for access is safer, if the planning system has one.

**Effort**

2 hours, including a check of the limits of the other fields.

### F6. Nothing corrects a false "your visit is booked" Medium

**Where**

[`assistant.ts` lines 64–67](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/assistant.ts)

**What**

The customer sees only the AI's own words. The prompt asks it to say "booked" only when the tool confirmed it. That is a request, not a check.

**Impact**

The same as F3 for the customer, but our own table is right.

**Evidence**

The booking fails and the invented AI answer claims success. How often a real model does this was not measured. In F6b and F6c one visit is booked and another fails, in a later round or in the same answer.

```
F6 the booking fails, but the assistant writes that it worked: wrong in 50 of 50 runs:
our status "failed", customer told only: "All set! Your visit is booked for Thursday morning."
```

**Fix**

When a booking attempt failed and no later attempt for the same appliance worked, the code adds its own sentence below the AI's text, for example: "Please note: no visit has been booked for OVEN-1 on 2026-07-16, morning." [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F6.patch)

**Not covered**

An AI that says "booked" without calling the tool at all. For that, show the visits from the database next to the chat. The sentence names the appliance by its id in the database; a customer needs the name they know.

**Effort**

3 hours.

### F7. Just after midnight, "tomorrow" is one day too early Low

**Where**

[`clock.ts` line 2](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/clock.ts)

**What**

`toISOString()` gives the date in UTC. In Amsterdam the new day starts one hour earlier in winter and two in summer. In that time the prompt tells the AI yesterday's date.

**Impact**

A visit on the wrong day, for customers who write between 00:00 and 01:00 or 02:00.

**Evidence**

The clock is set to 15 July, 00:30 in Amsterdam. The invented AI adds one day to the date in its prompt. F7b to F7d do the same at 00:30 on 1 January and in the two nights when the clocks change.

```
F7 the customer writes "tomorrow" at 00:30 in Amsterdam: wrong in 50 of 50 runs:
booked for 2026-07-15, not for 2026-07-16
```

**Fix**

Use the date where the customers live, with `Intl.DateTimeFormat` and `timeZone: 'Europe/Amsterdam'`. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F7.patch)

**Not covered**

The fix asks Node.js for the Canadian date format to get year-month-day. That is a habit of the format, not a promise. If it changes, these four tests fail.

**Effort**

1 hour.

### F8. Two customers with the same message id: the second is never answered Low

**Where**

[`schema.sql` line 8](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/schema.sql), [`assistant.ts` lines 29–33 and 46–53](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/service/src/assistant.ts)

**What**

A repeated message is recognised by its id alone, and the chat widget chooses the id. A message from another customer with the same id is taken for a repeat. The code rightly does not show the first customer's answer to the second, so the second gets 409, "in progress".

**Impact**

That customer gets no answer, also when the message is sent again. It needs ids that are not unique across customers, for example a counter in each conversation. With long random ids it does not happen.

**Evidence**

That it stays so after the second try is from reading the code.

```
F8 two customers send a message with the same id: wrong in 50 of 50 runs:
the second customer got 409, and 409 when the message was sent again
```

**Fix**

Make the id unique inside one conversation of one customer, and use all three values wherever a message is looked up. An existing table needs a migration. [Smallest fix](https://github.com/HungGithubUser/reliable-orders/blob/d5850430ed0d929a71a3a92f445703195f6fd3f5/fixes/F8.patch)

```
primary key (customer_id, conversation_id, id)
```

**Depends on**

How the widget makes its ids. Ask whoever builds it first.

**Effort**

1 hour.

## 5. Limits, and one decision for you

- **Decision: may the AI book without a clear yes?** Only the text of the tool asks it to wait until the customer chose a day. No code checks that, and none compares the day with the customer's words. If a wrong visit is expensive, show the visit and book it after a click.
- The service and the planning system were both made for this sample, so how the older system behaves was known from the start. In your code I first have to find that out, with its manual, its test system or your colleagues.
- Not tested: two copies of the service with all fixes, a planning system that saves the visit only after our look-up, and a real AI model.
- A second reading of the fixes found gaps in three of them: F1 (situations F1d to F1f), F4 (F4b) and F6 (F6b and F6c). They are repaired, and the situations are tests now. The same reading found F8.
- Read in the code, not tested: with the fix for F1, the check for an open booking and the new booking are two steps, so two requests at the same moment can both pass. And the 40 characters of F5 are counted as JavaScript counts them; a planning system may count a letter such as é or an emoji differently.
- A check does not prove that there are no other problems.

## Want this for your integration?

.NET or TypeScript, one AI feature and one system it writes to. One week, €450 fixed, or two weeks if you do not want AI tools used on your code. You are invoiced after delivery. No useful findings, no fee.

[How the check works](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html)
