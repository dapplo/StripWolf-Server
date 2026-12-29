using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using StripWolf.Server.Client;
using StripWolf.Server.Client.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var baseAddress = new Uri(builder.HostEnvironment.BaseAddress);
// Same origin: the browser sends the session cookie itself; every request carries X-Requested-With (CSRF guard, no Basic prompt)
// The page is read when a request is sent (NavigationManager.Uri changes before the new page loads), not on LocationChanged, which
// the router handles first
builder.Services.AddScoped(services =>
{
    var navigation = services.GetRequiredService<NavigationManager>();
    return new HttpClient(new XhrHeaderHandler(() => navigation.ToBaseRelativePath(navigation.Uri),
        () => navigation.NavigateTo(navigation.Uri, forceLoad: true)) { InnerHandler = new HttpClientHandler() }) { BaseAddress = baseAddress };
});
builder.Services.AddScoped<ApiClient>();
builder.Services.AddScoped<Session>();
builder.Services.AddScoped<Toaster>();
builder.Services.AddScoped<Interop>();
builder.Services.AddScoped<Prefs>();
builder.Services.AddScoped<MyMarks>();
builder.Services.AddScoped<OfflineBooks>();
// The UI language is chosen in js/language.js before Blazor starts (Blazor.start applicationCulture)
builder.Services.AddScoped<LanguageChoice>();
// Scoped lives as long as the app in WebAssembly: the queue (and its uploads) survives navigation
builder.Services.AddScoped<UploadQueue>();
builder.Services.AddScoped<LiveUpdates>();
builder.Services.AddScoped<NavHistory>();
builder.Services.AddScoped<SearchScopes>();

// js/language.js started Blazor with the UI language as applicationCulture, which Blazor passes on as LANG
LanguageChoice.UseLanguage(Environment.GetEnvironmentVariable("LANG"));
// Dates and times are shown in the browser's time zone (the WebAssembly runtime itself only knows UTC)
await LocalTime.LoadAsync(baseAddress);
await builder.Build().RunAsync();
