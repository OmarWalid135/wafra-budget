using Wafra.Core;

namespace Wafra.Core.Tests;

/// <summary>
/// Found while making the Play screenshots: a ledger created in Arabic (the first-run default) kept "نقدي" for the Cash wallet
/// after the user picked English. Built-in names follow the language only while the user has not renamed them.
/// </summary>
public sealed class DefaultNamesLanguageTests : TestBase
{
    [Fact]
    public void DefaultWalletsAndMemberFollowTheLanguage()
    {
        var s = Fresh("ar");
        s.Settings.Lang = "en";
        Assert.True(Core.RelocalizeDefaultNames(s));
        Assert.Equal("Cash", s.Wallets.Single(w => w.Id == "w_cash").Name);
        Assert.Equal("Bank", s.Wallets.Single(w => w.Id == "w_bank").Name);
        Assert.Equal("Me", s.Settings.Members.Single(m => m.Id == "m_me").Name);

        s.Settings.Lang = "ar";
        Assert.True(Core.RelocalizeDefaultNames(s));
        Assert.Equal("نقدي", s.Wallets.Single(w => w.Id == "w_cash").Name);
        Assert.Equal("أنا", s.Settings.Members.Single(m => m.Id == "m_me").Name);
        Assert.False(Core.RelocalizeDefaultNames(s));
    }

    [Fact]
    public void NamesTheUserTypedAreKept()
    {
        var s = Fresh("ar");
        Core.UpdateWallet(s, "w_bank", new WalletPatch { Name = "Arab Bank" });
        var bank = s.Wallets.Single(w => w.Id == "w_bank");
        var stamp = bank.UpdatedAt;
        s.Settings.Lang = "en";
        Core.RelocalizeDefaultNames(s);
        Assert.Equal("Arab Bank", bank.Name);
        Assert.Equal(stamp, bank.UpdatedAt);
        Assert.Equal("Cash", s.Wallets.Single(w => w.Id == "w_cash").Name);
    }
}
