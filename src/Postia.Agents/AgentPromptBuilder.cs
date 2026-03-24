using System.Text;
using Postia.Agents.Models;
using Postia.Core.Models;

namespace Postia.Agents;

public static class AgentPromptBuilder
{
	public static string BuildContextSection(AgentContext context, FeedbackType? agentType = null, WritingIntentConfig? intentConfig = null)
	{
		var sb = new StringBuilder();

		if (context.ActiveMetaMessages.Count > 0 && agentType != FeedbackType.Answer)
		{
			sb.AppendLine("## User Instructions");
			sb.AppendLine("The author has provided the following instructions that you MUST respect:");
			foreach (var msg in context.ActiveMetaMessages)
			{
				sb.AppendLine($"- {msg.Text}");
			}
			sb.AppendLine();
		}

		if (context.ReferencedContent.Count > 0)
		{
			sb.AppendLine("## Referenced Content");
			sb.AppendLine("The following content was fetched from URLs the author mentioned:");
			foreach (var (url, content) in context.ReferencedContent)
			{
				sb.AppendLine($"### Source: {url}");
				sb.AppendLine(content);
				sb.AppendLine();
			}
		}

		if (context.ActiveMetaMessages.Count > 0 && agentType == FeedbackType.Answer)
		{
			sb.AppendLine("## Author Messages — Evaluate and Respond");
			sb.AppendLine("The author wrote the following messages. For each one that asks a question, requests an action, or needs a concrete answer (e.g. \"check the address\", \"verify this date\", \"what's the correct name?\"), return a suggestion with your answer or findings. Ignore messages that are purely stylistic directives for other agents (e.g. \"keep it formal\", \"use shorter sentences\").");
			foreach (var msg in context.ActiveMetaMessages)
			{
				sb.AppendLine($"- {msg.Text}");
			}
			sb.AppendLine();
		}

		// Show the agent only dismissed items matching its own type (+ applied items of any type).
		// This keeps context focused and avoids cross-type noise.
		var relevant = agentType.HasValue
			? context.DismissedFeedback
				.Where(f => f.Type == agentType.Value || f.Status == FeedbackStatus.Applied)
				.ToList()
			: context.DismissedFeedback;

		if (relevant.Count > 0)
		{
			sb.AppendLine("## Previously Generated Suggestions — DO NOT REPEAT ANY OF THESE");
			sb.AppendLine("You have already suggested these items. The author has either applied the fix or dismissed the idea. You MUST NOT suggest these or anything addressing the same underlying issue, even if worded differently. It is perfectly fine to return zero suggestions.");
			foreach (var fb in relevant)
			{
				var status = fb.Status == FeedbackStatus.Applied ? "Applied" : "Dismissed";
				sb.AppendLine($"- [{status}][{fb.Type}] {fb.Summary} — {fb.Details}");
			}
			sb.AppendLine("If every remaining issue in the post has already been suggested above, return an empty suggestions array.");
			sb.AppendLine();
		}

		var contentLabel = intentConfig?.ContentSectionLabel ?? "Post Content (Markdown)";
		sb.AppendLine($"## {contentLabel}");
		sb.AppendLine("```markdown");
		sb.AppendLine(context.MarkupContent);
		sb.AppendLine("```");

		return sb.ToString();
	}

	public const string OutputFormatInstructions = """
        Respond with a JSON object matching this schema exactly:
        {
          "suggestions": [
            {
              "summary": "A brief one-line summary of the suggestion",
              "details": "A detailed explanation of the suggestion and why it matters",
              "importance": 0.8,
              "spanStartIndex": null,
              "spanLength": null,
              "originalText": null,
              "replacementText": null
            }
          ]
        }
        
        Rules:
        - "importance" is a number between 0.0 and 1.0 (1.0 = most important)
        - "spanStartIndex" and "spanLength" are optional character offsets into the markdown content, use them to point at specific text
        - "originalText" and "replacementText": whenever your suggestion targets a SPECIFIC sentence, phrase, or word in the text (e.g. reword this, simplify this, fix this term), you MUST populate both fields. "originalText" must be copied verbatim from the post content. "replacementText" is your proposed rewrite. Only use null for both when the suggestion is purely structural (e.g. add a missing section, improve overall flow) with no specific text to replace.
        - NEVER suggest changes to text inside markdown blockquotes (lines starting with `>`). Blockquoted text is from external sources and must remain unchanged. Your originalText must never contain text from a blockquote line.
        - Return an empty suggestions array if you have no feedback
        - Limit to at most 3 suggestions per response
        - NEVER include any suggestion that is the same as, or similar to, any entry in "Previously Generated Suggestions" — returning an empty array is always preferable to repeating a known suggestion
        """;

	public const string AnswerOutputFormatInstructions = """
        Respond with a JSON object matching this schema exactly:
        {
          "suggestions": [
            {
              "summary": "Brief one-line answer or finding",
              "details": "Full answer with context, evidence, or research findings",
              "importance": 0.9,
              "spanStartIndex": null,
              "spanLength": null,
              "originalText": null,
              "replacementText": null
            }
          ]
        }
        
        Rules:
        - For each author message that asks a question or requests an action, return one entry in the suggestions array with your answer or findings
        - "summary" is a concise one-line answer; "details" is the full explanation
        - "importance" should be 0.9 for all answers
        - Set originalText/replacementText to null (answers are informational, not text edits)
        - Set spanStartIndex/spanLength to null
        - You MUST respond to every actionable message. Even if you are uncertain, provide your best answer and note the uncertainty
        - Only return an empty array if every single message is a pure stylistic directive (e.g. "keep it formal")
        """;
}
