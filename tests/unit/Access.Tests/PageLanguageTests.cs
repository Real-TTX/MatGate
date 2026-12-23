using System.Security.Claims;
using Matgate.Web;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace Matgate.Access.Tests;

/// <summary>The language of a page (HtmlViews.Language): the user's own, the one asked for, the one chosen before, the browser's.</summary>
public sealed class PageLanguageTests
{
    private static DefaultHttpContext Request(string? accept = null, string? cookie = null, string? query = null, string? user = null)
    {
        var context = new DefaultHttpContext();
        if (accept is not null) { context.Request.Headers.AcceptLanguage = accept; }
        if (cookie is not null) { context.Request.Headers.Cookie = HtmlViews.LanguageCookie + "=" + cookie; }
        if (query is not null) { context.Request.QueryString = new QueryString("?lang=" + query); }
        if (user is not null) { context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("lang", user)], "test")); }
        return context;
    }

    [Theory]
    [InlineData("de-DE,de;q=0.9,en;q=0.8", "de")]
    [InlineData("de", "de")]
    [InlineData("DE-at", "de")]
    [InlineData("en-US,en;q=0.9,de;q=0.8", "en")]
    [InlineData("en;q=0.5,de;q=0.9", "de")]
    [InlineData("fr-FR,fr;q=0.9,de;q=0.7,en;q=0.5", "de")]
    [InlineData("fr-FR,fr;q=0.9", "en")]
    [InlineData("de;q=0,en", "en")]
    [InlineData("*", "en")]
    [InlineData("", "en")]
    [InlineData("not a language;;q=x", "en")]
    [InlineData(null, "en")]
    public void Without_a_choice_it_is_the_browsers(string? accept, string expected) =>
        Assert.Equal(expected, HtmlViews.Language(Request(accept)));

    [Fact]
    public void A_choice_counts_more_than_the_browser()
    {
        Assert.Equal("en", HtmlViews.Language(Request("de", cookie: "en")));
        Assert.Equal("de", HtmlViews.Language(Request("en", cookie: "de")));
        Assert.Equal("en", HtmlViews.Language(Request("de", cookie: "de", query: "en")));
    }

    [Fact]
    public void The_users_own_language_counts_most() =>
        Assert.Equal("en", HtmlViews.Language(Request("de", cookie: "de", query: "de", user: "en")));
}
