namespace Postia.Core.Models;

public class UserPreferences
{
	public WritingIntent WritingIntent { get; set; } = WritingIntent.BlogPost;
	public int MaxFeedbackItems { get; set; } = 5;
	public bool EnableFactCheck { get; set; } = true;
	public bool EnableStyleSuggestions { get; set; } = true;
	public HashSet<FeedbackType> EnabledFeedbackTypes { get; set; } =
	[
		FeedbackType.FactCheck,
		FeedbackType.Style,
		FeedbackType.Structure,
		FeedbackType.Terminology,
		FeedbackType.General
	];
}
