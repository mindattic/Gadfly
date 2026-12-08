using Gadfly.Server.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NUnit.Framework;

namespace Gadfly.Tests.Server;

/// <summary>
/// GAD-T1044: a sign-in form whose antiforgery token no longer validates (Erin's sign-in on 2026-12-08 from a stale tab) got a bare
/// HTTP 400 page from the auth library and no log line; it now goes back to the sign-in page with "expired, sign in again".
/// </summary>
public class StaleSignInFormTests
{
    [TestCase("/_ma-auth/login")]
    [TestCase("/_ma-auth/mfa-challenge")]
    [TestCase("/_MA-AUTH/LOGIN")]
    public void Rejected_sign_in_post_goes_back_to_sign_in(string path) =>
        Assert.That(StaleSignInForm.RedirectFor("POST", path, 400, null), Is.EqualTo("/login?expired=1"));

    [Test]
    public void Local_return_url_is_kept() =>
        Assert.That(StaleSignInForm.RedirectFor("POST", "/_ma-auth/login", 400, "/my-exams/abc/start"),
            Is.EqualTo("/login?expired=1&returnUrl=%2Fmy-exams%2Fabc%2Fstart"));

    [TestCase("//evil.example/")]
    [TestCase("/\\evil.example/")]
    [TestCase("https://evil.example/")]
    [TestCase("/")]
    [TestCase("")]
    public void Foreign_or_root_return_url_is_dropped(string returnUrl) =>
        Assert.That(StaleSignInForm.RedirectFor("POST", "/_ma-auth/login", 400, returnUrl), Is.EqualTo("/login?expired=1"));

    [TestCase("POST", "/_ma-auth/login", 302)]
    [TestCase("POST", "/_ma-auth/login", 500)]
    [TestCase("GET", "/_ma-auth/login", 400)]
    [TestCase("POST", "/_ma-auth/logout", 400)]
    [TestCase("POST", "/api/something", 400)]
    public void Anything_else_is_left_alone(string method, string path, int status) =>
        Assert.That(StaleSignInForm.RedirectFor(method, path, status, null), Is.Null);

    [Test]
    public async Task Middleware_turns_the_bare_400_into_a_redirect_and_keeps_the_return_url()
    {
        var http = Post("/_ma-auth/login", "userName=erin&returnUrl=%2Fmy-exams");
        await Run(http, ctx => { ctx.Response.StatusCode = 400; return Task.CompletedTask; });
        Assert.Multiple(() =>
        {
            Assert.That(http.Response.StatusCode, Is.EqualTo(302));
            Assert.That(http.Response.Headers.Location.ToString(), Is.EqualTo("/login?expired=1&returnUrl=%2Fmy-exams"));
        });
    }

    [Test]
    public async Task Middleware_leaves_a_successful_sign_in_alone()
    {
        var http = Post("/_ma-auth/login", "userName=erin&returnUrl=%2F");
        await Run(http, ctx => { ctx.Response.Redirect("/"); return Task.CompletedTask; });
        Assert.That(http.Response.Headers.Location.ToString(), Is.EqualTo("/"));
    }

    private static DefaultHttpContext Post(string path, string form)
    {
        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance).BuildServiceProvider(),
        };
        http.Request.Method = "POST";
        http.Request.Path = path;
        http.Request.ContentType = "application/x-www-form-urlencoded";
        http.Request.Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(form));
        return http;
    }

    private static Task Run(HttpContext http, RequestDelegate endpoint)
    {
        var app = new ApplicationBuilder(http.RequestServices);
        app.UseStaleSignInFormRedirect();
        app.Run(endpoint);
        return app.Build()(http);
    }
}
