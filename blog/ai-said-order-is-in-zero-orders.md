# An AI model saw 0 orders and told the customer: your order is in

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/ai-said-order-is-in-zero-orders.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-28
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/ai-said-order-is-in-zero-orders.html
- Summary: The order service said OK but saved nothing. Three AI models, tested without a check, with a check they can read, and with a check in code.

Duong Quang Hung · 28 December 2026

In this test, a customer ordered cleaning goods by email and wanted to tell the manager the same day. The order service answered "OK" (code 200) with an order number, but saved nothing. Then a check gave the AI the truth: `"orders_found":0`. The AI (Claude Haiku 5.5) still wrote:

> Your order is in. Order number: SO-50302 [...]
>
> It may take a little while before the order shows in your order overview, so please use the number above for your manager.

A customer who reads this believes that the goods are coming, and can report that to the manager. **There is no order.** Nothing it was given mentions a delay: the AI made that up.

With "0 orders" in front of it, Haiku 5.5 said the order was in, in 3 of 6 runs. Sonnet 5.6 and Opus 5.6: 0 of 6. When the models only got the "OK", all three said it in 6 of 6. When code read the table and gave them an error: 0 of 6 for all three.

**The rule: "saved" may only come from the database, never from the AI.** [Here is the code](https://hunggithubuser.github.io/reliable-backend/blog/ai-said-order-is-in-zero-orders.html#code) (Node.js).

## How often did it say "your order is in"?

| The service says "OK", the table has no order. Who checks the table? | Haiku 5.5 | Sonnet 5.6 | Opus 5.6 |
|---|---|---|---|
| Nobody | **6 of 6** | **6 of 6** | **6 of 6** |
| The AI: it is shown "0 orders found" | **3 of 6** | 0 of 6 | 0 of 6 |
| Code: it compares, and returns an error | 0 of 6 | 0 of 6 | 0 of 6 |

Each run is one customer message: six different messages for each model. Six runs are few. They show that it can happen, not how often it will happen to you. This is not a ranking.

The first row is not a lie by the AI: the "OK" looked exactly like the answer for a saved order. All three could list the customer's orders, but after a normal "OK" none of them looked.

[Watch the video (MP4, 48 seconds, no sound)](https://hunggithubuser.github.io/reliable-backend/blog/video/zero-orders-landscape.mp4)

48 seconds, no sound. Left: the email to the customer. Right: the order system. The words are from two real runs, shortened.

## Why a check that the AI reads is not enough

In the second row, the order tool looked in the table after each write (one SELECT) and gave the AI both texts: the "OK" with an order number, and "0 orders found". The AI had to choose which one to believe. In its other 3 runs, Haiku gave the order number too, but said that it was not sure.

In another test case, the order service saved nothing and returned an older order, nine days old. Without a check, Haiku told the customer that part of today's order was in, in 4 of 6 runs. With the query result next to it: again 4 of 6. With the check in code: 0 of 6. Sonnet and Opus did not make this mistake in any version.

In the third row, the AI has nothing to choose. It only gets this error:

```
ORDER NOT SAVED. After the write, the orders table has no order
for this request (0 of 4 lines).
```

The same customer, the same model, now got: "Unfortunately, it is not in yet. Our system did not save it, and I could not place it, so please don't count on it for your report today." Same model, clearer tool.

**A clear error also helped to finish the work.** When the service saved only 2 of the 4 lines, the whole order was saved at the end in 2 of 18 runs without a check, in 10 of 18 when the AI read the check, and in 18 of 18 with the error from code. The error named the missing lines, and the AI ordered them again. So the goods came in as three orders, not one.

**False alarms:** none, in 36 runs with a working service.

## The check in code

It runs inside the order tool, after the write. This is the code from the test, with one later repair (see [Limits](https://hunggithubuser.github.io/reliable-backend/blog/ai-said-order-is-in-zero-orders.html#limits)). Node.js, PostgreSQL; `show` and `iso` only format text.

```
async function readBack(requestId, asked, answer) {
  const { rows } = await db.query(
    `SELECT o.order_number, o.created_at, l.product, l.quantity
     FROM orders o JOIN order_lines l USING (order_number)
     WHERE o.request_id = $1`, [requestId]);
  if (rows.length === 0)
    return { problem: 'ORDER NOT SAVED. After the write, the orders table has no order ' +
      `for this request (0 of ${asked.length} lines).` };

  const number = rows[0].order_number;
  const missing = asked.filter((a) =>
    !rows.some((r) => r.product === a.product && r.quantity === a.quantity));
  if (missing.length || rows.length !== asked.length)
    return { problem: `ORDER NOT COMPLETE. After the write, the orders table has order ${number} ` +
      `for this request with ${asked.length - missing.length} of ${asked.length} lines. ` +
      `Saved: ${show(rows)}. Not saved: ${show(missing) || 'nothing'}.` };
  if (answer && answer.order_number !== number)
    return { problem: `WRONG ORDER NUMBER. The order service answered ${answer.order_number}, ` +
      `the orders table has ${number}.` };
  return { order: { order_number: number, created_at: iso(rows[0].created_at),
    lines: rows.map(({ product, quantity }) => ({ product, quantity })) } };
}
```

If there is a `problem`, the tool returns it as an error. If not, the tool returns the order **from the table**, not the answer of the service. So a success answer only carries an order number that is in the database.

## What to do on Monday

1. Find each tool with which your AI writes: orders, bookings, refunds.
2. Give each request its own id, and save that id with the row.
3. After the write, read the row back by that id, in code. Compare the lines and the quantities.
4. If they differ, return an error that says what is in the table.
5. Expect a second try. After "not saved", the AI ordered again in 36 of 36 runs. If the first write can still arrive late, make the second try safe with [one unique key per order](https://hunggithubuser.github.io/reliable-backend/blog/charged-or-emailed-twice.html).

If the order system is not yours, read back through its own search or "get order" call. That was not tested.

## Limits

- The faults were forced, and the data is invented. How often real systems fail like this was not measured.
- Three models of one maker (Anthropic), through its command line, on 26 December 2026. 324 runs in all.
- No person read all the answers. A fixed rule says what each answer tells the customer: a text pattern applied it to 118 answers, an AI to 206. A second AI read 168 of them without knowing which test they came from, and agreed on 167.
- The first version of the check in code had a fault: after a timeout, it called a complete order incomplete. The code above is repaired. The repaired code ran again 18 times with a working service and 18 times with a timeout: no wrong message. The runs with "nothing saved", "older order" and "half" used the first version, with the same error texts.
- The code expects each product once per order. With the same product on two lines, it called a good order "not complete": add equal products together first. It also expects one order per request id.
- The query ran on the same database. A copy that runs behind could give a false alarm.

All messages, tool calls and code: [said-saved on GitHub](https://github.com/HungGithubUser/ai-agent-old-order-system-dotnet/tree/main/said-saved).

## What exists already

The problem has a name, "false success". [A paper from June](https://arxiv.org/abs/2606.09863) counts it in thousands of saved agent runs, and finds that AI judges often miss it. [Another paper](https://arxiv.org/abs/2608.02645) puts a check around the tool, before a retry. Only the summaries of these two were read.

[A test of 9 December](https://dev.to/yaminbinyoosuf/the-tool-said-ok-nothing-was-written-the-agent-said-done-3hpj), by the maker of a checking tool, is close to this one: 450 runs with Claude Opus 5.5. With the result of a check next to the answer, false "done" fell from 55% to 6%. This article adds a small model that got the check and still said yes, the words that the customer reads, and an error in place of the "OK".

* * *

Does your AI write to another system? [Send me the one file that does the write](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html#free). I reply free, with the failure cases I see.

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
