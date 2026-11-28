namespace WorkTrace.App.Hosting;

/// <summary>Shown for every authenticated request while real mode is not wired yet.</summary>
public static class NotWiredPage
{
    public static Task WriteAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.ContentType = "text/html; charset=utf-8";
        return context.Response.WriteAsync("""
            <!DOCTYPE html>
            <html lang="pl">
            <head><meta charset="utf-8" /><title>WorkTrace</title>
            <style>body{font-family:Segoe UI,sans-serif;max-width:34rem;margin:4rem auto;color:#222}h1{font-size:1.3rem}</style>
            </head>
            <body>
            <h1>WorkTrace – tryb rzeczywisty nie jest jeszcze podłączony</h1>
            <p>Rejestrowanie i baza danych zostaną podłączone w kolejnym etapie. Do obejrzenia panelu uruchom program z parametrem <code>--demo</code>.</p>
            </body>
            </html>
            """);
    }
}
