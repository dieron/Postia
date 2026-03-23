namespace Postia.Core.Models;

public enum FeedbackType
{
	FactCheck,
	Style,
	Structure,
	Terminology,
	General,
	Answer
}

public enum FeedbackStatus
{
	Active,
	Dismissed,
	Applied,
	Resolved
}
