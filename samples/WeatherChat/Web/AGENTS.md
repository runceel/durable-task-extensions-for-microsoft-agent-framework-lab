# WeatherChat.Web

| Setting | Value |
|---------|-------|
| **Interactivity Mode** | Server |
| **Interactivity Scope** | Per-page |

## Rendering configuration
This project uses per-page Interactive Server with prerendering.
Created with `dotnet new blazor -int Server`.

Pages are static SSR by default. Only components that explicitly add `@rendermode InteractiveServer` become interactive.

## Adding new components
- Create new `.razor` files in `Components/Pages/` for routable pages or `Components/` for shared components.
- Static pages can use standard HTML forms with `[SupplyParameterFromForm]`.

## Data access
Interactive components run on the server via SignalR. Avoid using `HttpContext` in interactive components.
Browser APIs are not available during prerendering.
Do not set a render mode on `Routes` in `App.razor`; opt in at page level.
