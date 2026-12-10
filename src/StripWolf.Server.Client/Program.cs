using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using StripWolf.Server.Client;
using StripWolf.Server.Client.Services;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var baseAddress = new Uri(builder.HostEnvironment.BaseAddress);
// Same origin: the browser sends the session cookie itself; every request carries X-Requested-With (CSRF guard, no Basic prompt)
builder.Services.AddScoped(_ => new HttpClient(new XhrHeaderHandler { InnerHandler = new HttpClientHandler() }) { BaseAddress = baseAddress });
builder.Services.AddScoped<ApiClient>();
builder.Services.AddScoped<Session>();
builder.Services.AddScoped<Toaster>();
builder.Services.AddScoped<Interop>();
builder.Services.AddScoped<Prefs>();

await builder.Build().RunAsync();
