# Provider fixtures

Requests and responses that the adapter tests compare against. All pages were read on 2026-12-17. The examples hold no keys.

| Folder | Call | Source |
|---|---|---|
| `typesafe` | `POST https://api.typesafe.ai/v1/systemone` | Example "Call it: the API" on https://docs.typesafe.ai/introduction/quickstart.md, unchanged |
| `openrouter` | `POST https://openrouter.ai/api/v1/decisions` | One real call made on 2026-12-17. The generation id is replaced. Shape: https://openrouter.ai/docs/guides/features/decisions-schema.md |
| `openai` | `POST https://api.openai.com/v1/decisions` | "Example" and "Response example" on https://developers.openai.com/api/reference/resources/decisions/methods/create.md, unchanged |
| `gemini` | `POST https://generativelanguage.googleapis.com/v1beta/decisions` | "Ask multiple questions" on https://ai.google.dev/gemini-api/docs/decisions.md.txt, unchanged |
| `vercel-ai-gateway` | `POST https://ai-gateway.vercel.sh/v1/decisions` | "Example request" and "Response format" on https://vercel.com/docs/ai-gateway/sdks-and-apis/openai-decisions.md, unchanged |
| `cloudflare` | `POST https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2` | Request: "Usage" on https://developers.cloudflare.com/workers-ai/models/clef-2/index.md, unchanged. Response: the page has no example, so it is written by hand from https://developers.cloudflare.com/workers-ai/models/clef-2/schema-output.json |

Only the OpenRouter pair comes from a real call. The others show what the documentation promises.
