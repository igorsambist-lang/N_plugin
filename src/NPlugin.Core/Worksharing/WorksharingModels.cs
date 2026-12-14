using System;
using System.Collections.Generic;
using System.Linq;

namespace NPlugin.Core.Worksharing;

public enum WorksharingItemKind
{
    UserWorkset,
    StandardWorkset,
    FamilyWorkset,
    ViewWorkset,
    OtherWorkset,
    BorrowedElement
}

/// <summary>Элемент владения в работе над моделью: рабочий набор любого вида или заимствованный элемент.</summary>
public sealed class WorksharingItemInfo
{
    public WorksharingItemKind Kind { get; set; }
    public string WorksetName { get; set; } = "";
    public string ElementName { get; set; } = "";
    public string Owner { get; set; } = "";

    public bool IsWorkset => Kind != WorksharingItemKind.BorrowedElement;

    public string DisplayName => IsWorkset
        ? WorksetName
        : (string.IsNullOrEmpty(WorksetName) ? ElementName : $"{ElementName}  ·  {WorksetName}");
}

/// <summary>Сводка по пользователю, за которым закреплены наборы и/или элементы в модели.</summary>
public sealed class WorksharingOwnerSummary
{
    public string Owner { get; set; } = "";
    public bool IsCurrentUser { get; set; }
    public int UserWorksets { get; set; }
    public int StandardWorksets { get; set; }
    public int FamilyWorksets { get; set; }
    public int ViewWorksets { get; set; }
    public int OtherWorksets { get; set; }
    public int BorrowedElements { get; set; }

    public int TotalWorksets => UserWorksets + StandardWorksets + FamilyWorksets + ViewWorksets + OtherWorksets;
    public int TotalCount => TotalWorksets + BorrowedElements;
}

public static class WorksharingAnalyzer
{
    public static List<WorksharingOwnerSummary> Aggregate(IEnumerable<WorksharingItemInfo> items, string currentUser)
    {
        var byOwner = new Dictionary<string, WorksharingOwnerSummary>(StringComparer.OrdinalIgnoreCase);
        if (items != null)
        {
            foreach (var item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Owner))
                    continue;

                var owner = item.Owner.Trim();
                if (!byOwner.TryGetValue(owner, out var summary))
                {
                    summary = new WorksharingOwnerSummary
                    {
                        Owner = owner,
                        IsCurrentUser = !string.IsNullOrWhiteSpace(currentUser) &&
                                        string.Equals(owner, currentUser.Trim(), StringComparison.OrdinalIgnoreCase),
                    };
                    byOwner[owner] = summary;
                }

                switch (item.Kind)
                {
                    case WorksharingItemKind.UserWorkset: summary.UserWorksets++; break;
                    case WorksharingItemKind.StandardWorkset: summary.StandardWorksets++; break;
                    case WorksharingItemKind.FamilyWorkset: summary.FamilyWorksets++; break;
                    case WorksharingItemKind.ViewWorkset: summary.ViewWorksets++; break;
                    case WorksharingItemKind.OtherWorkset: summary.OtherWorksets++; break;
                    case WorksharingItemKind.BorrowedElement: summary.BorrowedElements++; break;
                }
            }
        }

        return byOwner.Values
            .OrderByDescending(s => s.IsCurrentUser)
            .ThenByDescending(s => s.TotalCount)
            .ThenBy(s => s.Owner, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public static List<WorksharingItemInfo> Filter(
        IEnumerable<WorksharingItemInfo> items,
        string owner,
        WorksharingItemKind? kind = null)
    {
        if (items == null)
            return new List<WorksharingItemInfo>();

        return items
            .Where(i => i != null &&
                        (string.IsNullOrEmpty(owner) || string.Equals(i.Owner, owner, StringComparison.OrdinalIgnoreCase)) &&
                        (!kind.HasValue || i.Kind == kind.Value))
            .OrderBy(i => i.Kind)
            .ThenBy(i => i.WorksetName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(i => i.ElementName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
