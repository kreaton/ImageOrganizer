using ImageOrganizer.Core;

namespace ImageOrganizer.Tests;

public sealed class CameraChoicesTests
{
    private readonly CameraChoices _choices = new(
    [
        new("Canon EOS 5D", "Canon", "Canon EOS 5D"),
        new("Apple iPhone 6", "Apple", "iPhone 6"),
        new("Apple iPhone 12", "Apple", "iPhone 12"),
        new("Apple", "Apple", null),
        new(null, null, null),
    ]);

    [Fact]
    public void Nothing_chosen_offers_everything() =>
        Assert.Equal(["Apple", "Canon", "(none)"], _choices.Offered(CameraPart.Make, new()));

    [Theory]
    [InlineData("apple", "Apple, Apple iPhone 12, Apple iPhone 6", "iPhone 12, iPhone 6, (none)")]
    [InlineData("Canon", "Canon EOS 5D", "Canon EOS 5D")]
    [InlineData("not Apple", "Canon EOS 5D, (none)", "Canon EOS 5D, (none)")]
    [InlineData("(none)", "(none)", "(none)")]
    public void A_make_offers_only_its_cameras_and_models(string make, string cameras, string models)
    {
        var selection = new CameraSelection(Make: make);
        Assert.Equal(cameras, string.Join(", ", _choices.Offered(CameraPart.Camera, selection)));
        Assert.Equal(models, string.Join(", ", _choices.Offered(CameraPart.Model, selection)));
        Assert.Equal(["Apple", "Canon", "(none)"], _choices.Offered(CameraPart.Make, selection)); // so another can be ticked too
    }

    [Fact]
    public void A_model_or_camera_offers_only_its_make()
    {
        Assert.Equal(["Apple"], _choices.Offered(CameraPart.Make, new(Model: "iPhone 6")));
        Assert.Equal(["Apple iPhone 6"], _choices.Offered(CameraPart.Camera, new(Model: "iPhone 6")));
        Assert.Equal(["Canon"], _choices.Offered(CameraPart.Make, new(Camera: "Canon EOS 5D")));
    }

    [Fact]
    public void A_name_that_is_not_there_limits_nothing() =>
        Assert.Equal(["Apple", "Canon", "(none)"], _choices.Offered(CameraPart.Make, new(Model: "iPhnoe")));

    [Fact]
    public void A_new_choice_takes_out_what_no_longer_fits()
    {
        Assert.Equal(new CameraSelection("Apple iPhone 6", "Apple", "iPhone 6"),
            _choices.Follow(CameraPart.Make, new("Apple iPhone 6, Canon EOS 5D", "Apple", "Canon EOS 5D, iPhone 6")));
        Assert.Equal(new CameraSelection("", "Canon", ""),
            _choices.Follow(CameraPart.Make, new("Apple iPhone 6", "Canon", "iPhone 6")));
        Assert.Equal(new CameraSelection("", "", "Canon EOS 5D"),
            _choices.Follow(CameraPart.Model, new("Apple iPhone 6", "Apple", "Canon EOS 5D")));
    }

    [Fact]
    public void The_other_two_also_fit_each_other_afterwards() =>
        Assert.Equal(new CameraSelection("Apple iPhone 6", "Apple", ""),
            _choices.Follow(CameraPart.Make, new("Apple iPhone 6", "Apple", "iPhone 12")));

    [Fact]
    public void What_still_fits_or_is_not_known_stays()
    {
        foreach (var selection in new CameraSelection[]
                 {
                     new("Apple iPhone 6", "Apple, Canon", "iPhone 6"),
                     new("Apple iPhone 6", "", "iPhone 6"),
                     new("Apple iPhone 6", "Aple", "iPhone 6"),
                     new(null, "Apple", "iPhone 99"),
                     new(null, "Apple", "not Canon EOS 5D"),
                 })
            Assert.Equal(selection, _choices.Follow(CameraPart.Make, selection));
    }
}
