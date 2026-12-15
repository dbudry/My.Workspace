using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using My.Client.Components.Crm;
using Xunit;

namespace My.Tests.Components;

public class CloseDateRangePickerTests : BunitContext, IAsyncLifetime
{
    public CloseDateRangePickerTests()
    {
        Services.AddMudServices();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<IComponent> Open(List<(DateTime? From, DateTime? To)> raised) =>
        Render(builder =>
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<CloseDateRangePicker>(1);
            builder.AddAttribute(2, "RangeChanged", EventCallback.Factory.Create<(DateTime? From, DateTime? To)>(this, raised.Add));
            builder.CloseComponent();
        });

    private static List<AngleSharp.Dom.IElement> Days(IRenderedComponent<IComponent> cut) =>
        cut.FindAll("button.mud-picker-calendar-day").Where(day => !day.ClassList.Contains("mud-day-outside-month")).ToList();

    [Fact]
    public void One_click_raises_nothing_and_two_clicks_raise_one_ordered_range()
    {
        var raised = new List<(DateTime? From, DateTime? To)>();
        var cut = Open(raised);

        cut.FindAll("input")[0].Click();
        cut.WaitForState(() => cut.FindAll("button.mud-picker-calendar-day").Count > 0);
        Days(cut)[9].Click();
        Assert.Empty(raised);

        Days(cut)[19].Click();
        var range = Assert.Single(raised);
        Assert.NotNull(range.From);
        Assert.NotNull(range.To);
        Assert.True(range.From < range.To);
    }

    [Fact]
    public void Typing_only_the_start_leaves_the_end_open()
    {
        var raised = new List<(DateTime? From, DateTime? To)>();
        var cut = Open(raised);

        cut.FindAll("input")[0].Change("12/01/2026");
        cut.FindAll("input")[0].Blur();

        var range = Assert.Single(raised);
        Assert.Equal(new DateTime(2026, 12, 1), range.From);
        Assert.Null(range.To);
    }

    [Fact]
    public void A_half_range_the_parent_ignores_stays_typed_after_the_parent_re_renders()
    {
        DateTime? from = null;
        DateTime? to = null;
        var cut = Render(builder =>
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<CloseDateRangePicker>(1);
            builder.AddAttribute(2, "From", from);
            builder.AddAttribute(3, "To", to);
            // Ignores a range with an open end, like the report's Close Dates view.
            builder.AddAttribute(4, "RangeChanged", EventCallback.Factory.Create<(DateTime? From, DateTime? To)>(this, _ => { }));
            builder.CloseComponent();
        });

        cut.FindAll("input")[0].Change("12/01/2026");
        cut.FindAll("input")[0].Blur();
        cut.Render();

        Assert.Contains("12/01/2026", cut.FindAll("input")[0].GetAttribute("value"));
    }

    // A parent that answers a cleared field by going back to fixed dates, like Close Dates does.
    private sealed class ResetHost : ComponentBase
    {
        public DateTime From { get; } = new(2026, 11, 1);
        public DateTime To { get; } = new(2027, 1, 31);

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenComponent<MudPopoverProvider>(0);
            builder.CloseComponent();
            builder.OpenComponent<CloseDateRangePicker>(1);
            builder.AddAttribute(2, "From", (DateTime?)From);
            builder.AddAttribute(3, "To", (DateTime?)To);
            builder.AddAttribute(4, "RangeChanged", EventCallback.Factory.Create<(DateTime? From, DateTime? To)>(this, _ => { }));
            builder.CloseComponent();
        }
    }

    [Fact]
    public void Clearing_the_field_shows_the_parents_dates_again_when_the_parent_keeps_them()
    {
        var cut = Render<ResetHost>();
        Assert.Contains("2026", cut.FindAll("input")[0].GetAttribute("value"));

        cut.Find("button.mud-input-clear-button").Click();

        cut.WaitForAssertion(() =>
        {
            Assert.Contains("2026", cut.FindAll("input")[0].GetAttribute("value"));
            Assert.Contains("2027", cut.FindAll("input")[1].GetAttribute("value"));
        });
    }

    Task IAsyncLifetime.InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        if (Services is IAsyncDisposable asyncProvider)
            await asyncProvider.DisposeAsync();
    }
}
