using MeloPix.Services;

namespace MeloPix.Tests;

public class SetUpTests
{
    private readonly FakePhone _phone = new() { Problem = new PhoneException(PhoneProblem.NeverSynced, "x") };
    private readonly MainViewModel _model;

    public SetUpTests()
    {
        // FindPhone works on such a phone; only reading fails. The fake fails at both, which leads to the same state.
        _model = new MainViewModel(_phone) { ConfirmSetUp = () => true };
        _model.RefreshPhoneAsync(retry: true).Wait();
    }

    private async Task SetUp()
    {
        _model.SetUpCommand.Execute(null);
        for (int i = 0; i < 200 && (_model.IsBusy || _model.PhoneState == PhoneState.Searching); i++) await Task.Delay(10);
        await Task.Delay(50);
    }

    [Fact]
    public async Task ANewPhoneIsSetUpAfterTheQuestion()
    {
        Assert.True(_model.NeedsSetup);
        await SetUp();
        Assert.Equal(1, _phone.Prepared);
        Assert.False(_model.NeedsSetup);
        Assert.Equal(PhoneState.Ready, _model.PhoneState);
        Assert.Contains("is ready", _model.Notice);
    }

    [Fact]
    public async Task NothingHappensWithoutAYes()
    {
        _model.ConfirmSetUp = () => false;
        await SetUp();
        Assert.Equal(0, _phone.Prepared);
        Assert.True(_model.NeedsSetup);
    }

    [Fact]
    public async Task AFailedSetUpSaysWhyAndCanBeRepeated()
    {
        _phone.OnPrepare = () => throw new PhoneException(PhoneProblem.OtherAppOpen, "x");
        await SetUp();
        Assert.StartsWith("The setup didn't finish. Close iTunes", _model.PhoneDetail);
        Assert.True(_model.NeedsSetup);
        _phone.OnPrepare = null;
        await SetUp();
        Assert.Equal(PhoneState.Ready, _model.PhoneState);
    }

    [Theory]
    [InlineData(PhoneProblem.UnclearLibrary)]
    [InlineData(PhoneProblem.NoMusicLibrary)]
    [InlineData(PhoneProblem.NoPhone)]
    public async Task OtherProblemsNeverOfferIt(PhoneProblem problem)
    {
        _phone.Problem = new PhoneException(problem, "x");
        await _model.RefreshPhoneAsync(retry: true);
        Assert.False(_model.NeedsSetup);
        Assert.False(_model.SetUpCommand.CanExecute(null));
    }
}
