# TryonBackend – backend only
ASP.NET Core Web API (.NET 10) for the existing SQL Server database `tryon`. No frontend is included.

## Configure credentials securely
From this project directory run:
```powershell
dotnet user-secrets init
dotnet user-secrets set "ConnectionStrings:DefaultConnection" 'Server=app.dikshitech.com;Database=tryon;User Id=YOUR_SQL_LOGIN;Password=YOUR_NEW_PASSWORD;Encrypt=True;TrustServerCertificate=True;'
```
Replace placeholders locally. Rotate the SQL password previously exposed in chat. Never share `dotnet user-secrets list` output.

## Run
```powershell
dotnet restore
dotnet build
dotnet run
```
Open `/swagger` at the local URL printed by `dotnet run`.

## API modules
`/api/genders`, `/api/categories`, `/api/gender-categories`, `/api/products`, `/api/products/{productId}/images`.
Products support `?genderId=2&categoryId=1`. DELETE for genders/categories/mappings/products deactivates records. Image DELETE removes the file and DB row.

The backend maps to existing tables and does not run migrations or create tables. Confirm the live SQL schema matches the provided column names/types. Database connectivity is not verified by generating this project. Image upload accepts JPG/JPEG/PNG/WebP up to 5 MB each.

## DIKSHI assistant
The backend exposes `POST /api/assistant/chat` for text and `POST /api/assistant/audio` for multipart audio (`audio` file field, optional `contextJson` field). Both return the assistant reply, updated slot context, and products matched from the existing catalogue. Send the returned `context` with the next request to preserve language and relevant filters. Independent searches clear unspecified filters; clear refinements carry them forward. The context also includes IDs of the last returned products; the backend reloads their current active catalogue details and prices before handling relative requests such as “cheaper,” “similar,” or “another design.” Search results are capped at 20 products and include `totalMatches`.

Configure provider credentials using User Secrets or environment variables; never add keys to `appsettings.json` or frontend code:
```powershell
dotnet user-secrets set "Assistant:Sarvam:ApiKey" "YOUR_SARVAM_KEY"
dotnet user-secrets set "Assistant:Gemini:ApiKey" "YOUR_GEMINI_KEY"
```
Equivalent environment variable names are `Assistant__Sarvam__ApiKey` and `Assistant__Gemini__ApiKey`.
The service uses Sarvam `saaras:v4` and defaults Gemini to `gemini-3.5-flash-lite`. Optional model/base URL overrides use `Assistant:Gemini:Model`, `Assistant:Sarvam:BaseUrl`, and `Assistant:Gemini:BaseUrl`.
Audio uploads are limited to 20 MB and 30 seconds. WAV duration is checked before upload; Sarvam enforces its 30-second limit for other supported formats.

Gemini extracts budget relations semantically into one canonical shape: `lower_limit` uses `budgetMinimum`, `upper_limit` uses `budgetMaximum`, `range` uses both, and `exact`/`approximate` use `budgetAmount`. Approximate ranges apply the benchmark's ±20% rule. Explicit bounds are inclusive in catalogue filtering; active budgets exclude products whose SQL price is NULL, while searches without a budget include Price on Request. Free-form descriptive preferences are used by Gemini to semantically rank actual SQL catalogue candidates rather than requiring an exact phrase in product text. Product IDs are checked against those candidates before returning cards; missing attributes are never invented.

Run the offline assistant tests with:
```powershell
dotnet test Tests\TryonBackend.OfflineTests.csproj
```
The natural-language regression suite covers 199 individual messages and four five-turn conversations across English, Tamil and Tanglish. Its Gemini responses are mocked: passing verifies request forwarding, structured extraction handling and context resolution, not live Gemini interpretation or SQL catalogue coverage. Those require a separate live integration check.
`AssistantCatalogQueryTests` uses EF Core's SQL Server provider to generate and verify the filtered, ordered candidate SQL without opening a database connection; live SQL execution remains a separate check.
