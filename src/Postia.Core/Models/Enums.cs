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

public enum WritingIntent
{
	BlogPost,
	SocialMediaPost,
	Email,
	ShortMessage,
	Answer,
	Explanation,
	Feedback,
	Complaint,
	Request,
	Proposal,
	Review,
	CoverLetter,
	Announcement,
	Newsletter,
	TechnicalGuide,
	Tutorial,
	OpinionPiece,
	CreativeWriting
}
