# I searched 262 forward deployed engineer adverts. One names C#

Markdown version of https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html (cite that URL).

- Author: Duong Quang Hung
- Published: 2026-12-25
- Canonical URL: https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html
- Summary: Can a .NET developer become a forward deployed engineer? 215 of 262 adverts name Python, one names C#. What carries over, what to learn, when to apply.

[Duong Quang Hung](https://hunggithubuser.github.io/reliable-backend/forward-deployed.html), .NET backend engineer, available for part-time work and fixed-price reviews · 25 December 2026

A "forward deployed engineer" builds software inside a customer's company, today mostly to connect AI to the systems already there. If you have years of .NET and integration work, are you one? I searched 262 adverts: 215 name Python, one names C#. Then I compared the job with my own CV.

**The building half of the job is work you know: old systems, integrations, data, failures. Three things don't come with it: using a model whose answers can be wrong, working directly with the customer, and usually Python.** You don't need to have trained a model. You do need to have built something with one, and to know how often it was wrong.

I'm a .NET backend engineer. I have never had the title, and I work remotely, with a few days of travel a year at most. So this is not advice from inside the job.

Go to: [apply now, or build something first?](https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html#should-you-apply) · [what carries over from .NET](https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html#what-carries-over) · [what to learn, in order](https://hunggithubuser.github.io/reliable-backend/blog/dotnet-forward-deployed-engineer.html#what-to-learn-next)

## The adverts ask for customer work first, then integration

The largest count I found is [1,412 open roles on 5 December 2026](https://thefdebook.com/blog/fde-job-market-december-2026.html), by Noureddine Haouari, who also sells a book about the job. It counts words in adverts, and about one role in five is not an engineer's. This is my selection; "ownership" comes first, with 77%.

| Named in the advert | Share of roles |
|---|---|
| Communication between technical and non-technical people | 70% |
| Finding out what the customer needs (discovery) | 65% |
| APIs and integrations | 64% |
| Python | 56% |
| LLMs and generative AI | 45% |
| Agents | 44% |
| Evals (measuring how good the AI's answers are) | 16% |

Half of the adverts mention travel. Where they give a share, the median is 40%. The median minimum experience is 5 years, but 46% of the adverts that state a minimum accept 1 to 4.

Two adverts show how far apart the jobs are. Both were open on 25 December 2026:

- [OpenAI in Munich](https://openai.com/careers/forward-deployed-engineer-munich/) wants people who "have built or deployed systems powered by LLMs or generative models". It also asks for 5+ years including customer-facing work, three office days a week and up to 50% travel.
- [Palantir in Chicago](https://jobs.lever.co/palantir/7ea66860-ae93-4139-9388-b7284cb33f37) asks for 1+ years, strong coding, and travel up to 25%, "flexible based on personal preferences". Its list of requirements does not mention AI experience.

## Of 262 adverts I searched, one names C#

On 25 December 2026 I searched the public job feeds of AI and software companies that I picked. In 23 of them I found 262 different adverts for forward deployed engineers. **215 name Python. One names C#**, in a list of languages: [a mixed reality role at Palantir](https://jobs.lever.co/palantir/96a0ce26-cf84-4fa8-934b-acc4363620b2). My choice is not the whole market, and a word search misses things. [All 262 adverts are in one list](https://hunggithubuser.github.io/reliable-backend/blog/fde-adverts-data.html) that you can filter and download.

![Bar chart of 262 forward deployed engineer adverts by the language they name: Python 215, TypeScript or JavaScript 153, Java 86, C++ 56, SQL 51, Go 27, Scala 21, C# or .NET 1. An advert can name several.](https://hunggithubuser.github.io/reliable-backend/blog/img/fde-adverts-by-language.svg)

TypeScript or JavaScript is in 153 of them. If you also write the front end of your .NET systems, you already have the second most named language.

.NET roles do exist outside that group. In September 2026 [IFS in London](https://careers.ta.com/companies/ifs/jobs/92121214-forward-deployed-engineer) advertised one on a product with a .NET 10 backend, "ideally C#/.NET". It also asked for optimization experience. On 26 December 2026 I found one that puts C# first: [Modus Create, for Colombia](https://www.moduscreate.com/careers/8210852003?gh_jid=8210852003), asks for "deep production expertise in C# and legacy .NET Framework (4.x)" and 10+ years of experience.

### Can you do it without Python?

Sometimes. 47 of the 262 adverts do not name it, and some leave the language open: OpenAI writes "Python, JavaScript, or comparable stacks". I would still not count on C# alone.

## What carries over, and what doesn't

The last column is my own position, from my CV and public code.

| Part of the work | What carries over from .NET | What doesn't | How to show it | Where I stand |
|---|---|---|---|---|
| **Connecting to old systems** | APIs, queues, SQL, odd file formats, mapping one system's data to another's | Getting access and answers in a company you don't know | A small public integration with a system that misbehaves | Paid work: refund checks that take a CRM's requests from Kafka and send the decisions back (at an international software consultancy); an admin platform on legacy databases (at a travel and loyalty platform) |
| **Handling failure** | Timeouts, retries, duplicates, recovery after a crash | Very little: an AI feature that writes data needs all of it | A test that fails when you remove the protection | Most of my public work. The [tests](https://github.com/HungGithubUser/eshop-reliability-review) are public |
| **Using a model** | Validation, typed contracts, logging | The same input can give a different answer, and a wrong answer can look right | One feature, with its error count | Paid work: I led an AI project at a travel and loyalty platform that converts unstructured flight booking data into structured records |
| **Measuring the AI** | The habit of testing | A pass or fail per test is not enough. You need a set of examples and a rate | Test examples fixed before the first run, and all results published | I tested [30 AI-written versions of one service](https://hunggithubuser.github.io/reliable-backend/blog/ai-written-code-in-production.html). That measures code, not a live AI feature. |
| **Finding out what to build** | Questions about edge cases | Sitting with users, and saying no to the wrong project | A one-page note: the problem, what you left out, and why | Paid work: as a consultant and backend lead at an international software consultancy I talked to the client's people and helped decide what to build. I have no public example |
| **Changing the product** | Good bug reports | Turning one customer's problem into something all customers get | One example of a change you caused | Gap: no example I can show |
| **Being there** | Nothing | Travel, office days, a time zone near the customer | Say what you can do before the first call | Mostly a gap: remote, a few days on site a year at most |
| **Python** | Programming itself | The language, its tools and AI libraries | One small working tool in Python | Partly: I have used it at work, but not for web apps |

With my gaps, the OpenAI role above is not for me. What I can honestly offer is the backend part of such a project. Your last column may look better. If you have spent years on site with customers, you may already have the part that is hardest to learn from a screen.

## The .NET habit that helps most: don't trust the input

Say a model reads an order email and returns a product, a quantity and a unit. JSON in the right shape can still hold the wrong product. So the model proposes, and ordinary code decides:

```
record Product(string[] Units, int LargestNormalOrder);
record ProposedLine(string ProductCode, int Quantity, string Unit);

static class OrderCheck
{
    // null means: our code may enter this line. Anything else goes to a person.
    public static string? ReasonForPerson(
        ProposedLine line, IReadOnlyDictionary<string, Product> catalogue)
    {
        // A field missing from the model's JSON can arrive here as null.
        if (line.ProductCode is null || !catalogue.TryGetValue(line.ProductCode, out var product))
            return $"Unknown product: {line.ProductCode}";
        if (!product.Units.Contains(line.Unit))
            return $"Unclear unit: {line.Unit}";
        if (line.Quantity < 1 || line.Quantity > product.LargestNormalOrder)
            return $"Unusual quantity: {line.Quantity}";
        return null;
    }
}
```

You have written code like this for years. The new part is what it cannot catch. If the customer wrote 12 and the model read 21, every check can still pass. Only a comparison with known right answers shows how often that happens.

Then comes the part you know again. The old system saves the order, but its answer never arrives. Send it again? In [my test of .NET's standard retry handler](https://hunggithubuser.github.io/reliable-backend/blog/httpclient-standard-resilience-handler-post-retry-duplicate-dotnet.html), one such call to a slow server created three orders.

## What to learn next, in this order

All of this is free to read. Calls to a hosted model can cost money; the Microsoft course also has a route with models on your own computer.

1. **Call a model from C# and get typed data back.** Microsoft's [structured output quickstart](https://learn.microsoft.com/en-us/dotnet/ai/quickstarts/structured-output) is the shortest start. [Generative AI for Beginners .NET](https://github.com/microsoft/Generative-AI-for-beginners-dotnet) has five lessons with code.
2. **Measure it.** Read Anthropic's [guide to evals](https://www.anthropic.com/research/demystifying-evals-for-ai-agents). It says 20 to 50 simple tasks from real failures are a great start. .NET has its own [evaluation libraries](https://learn.microsoft.com/en-us/dotnet/ai/evaluation/libraries), but for an order line, comparing with the right answer is enough.
3. **Try to trick it.** Text in an email can act as an instruction to the model. OWASP explains [prompt injection](https://genai.owasp.org/llmrisk/llm01-prompt-injection/) and how to limit the damage.
4. **Give a model one read-only tool.** MCP is a standard way to connect AI apps to other systems. Build a [minimal MCP server in C#](https://learn.microsoft.com/en-us/dotnet/ai/quickstarts/build-mcp-server) that answers one question from a test database.
5. **Write one small tool in Python.** The [official tutorial](https://docs.python.org/3/tutorial/index.html) is enough to begin. Rewrite the measuring script from step 2.

Put steps 1 to 3 into one public project: a model in front of a stand-in for an old system. Publish four numbers: entered correctly, given to a person, entered wrongly, lost. Publish them even if they look bad.

This is mine: [an AI in front of an old order system, broken 10 ways](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html), with the one wrong order.

No course replaces the customer part. In your present job, ask to join the call where a user explains the problem. Write down what they need, and check it with them.

## So, are you one of those?

- **Apply now** if you have worked directly with customers, can travel, and have built one feature with a model. Say openly that C# is your main language.
- **Build the project first** if you have the integration work but nothing with a model.
- **Look for integration or backend work on AI projects instead** if you can't travel much or don't want to run customer meetings. That is where I look, because of the travel.

Whichever it is, don't put the title on your CV if you haven't had it. "I connected these two systems, and this is what happened when one failed" tells an employer more.

* * *

**Want to see such a project before you build one?** [Switch one check off in nine order emails](https://hunggithubuser.github.io/reliable-backend/blog/try-ai-order-emails.html), in your browser. Then [run the code and break it yourself](https://hunggithubuser.github.io/reliable-backend/blog/ai-agent-old-order-system-dotnet.html#run-it). It needs no AI key.

Do you need someone for the backend part of this work? I do that, remote and part-time: [what I offer and what it costs](https://hunggithubuser.github.io/reliable-backend/en.html).

Written with AI tools.

* * *

This article is published by Duong Quang Hung, a .NET backend engineer in Ho Chi Minh City, who does paid work for .NET teams: fixed-price bug fixes and message-processing reliability reviews (https://hunggithubuser.github.io/reliable-backend/en.html).
