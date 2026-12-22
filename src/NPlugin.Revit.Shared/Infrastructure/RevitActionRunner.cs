using System;
using System.Collections.Generic;
using Autodesk.Revit.UI;
using Autodesk.Revit.DB;

using Loc = NPlugin.Core.Localization.Loc;

namespace NPlugin.Infrastructure;

/// <summary>
/// Выполняет действия в контексте Revit через ExternalEvent. Окна создаются на потоке Revit,
/// поэтому обработчик события и окна работают в одном потоке и обмен данными с ViewModel безопасен.
/// </summary>
public class RevitActionRunner : IExternalEventHandler
{
    private readonly object _gate = new object();
    private readonly Queue<Action<UIApplication>> _actions = new Queue<Action<UIApplication>>();
    private bool _scheduled;

    public RevitActionRunner()
    {
        Event = ExternalEvent.Create(this);
    }

    public ExternalEvent Event { get; }

    public void Run(Action<UIApplication> action)
    {
        if (action == null) throw new ArgumentNullException(nameof(action));
        lock (_gate)
        {
            _actions.Enqueue(action);
            if (_scheduled) return;
            var request = Event.Raise();
            if (request == ExternalEventRequest.Accepted || request == ExternalEventRequest.Pending)
            {
                _scheduled = true;
                return;
            }
            _actions.Clear();
            var message = "Revit не принял действие. Повторите операцию после завершения текущей команды (" + request + ").";
            NPlugin.Core.Log.Warn(message);
            TaskDialog.Show("N Plugin", message);
        }
    }

    public void RunForDocument(Document document, Action<UIApplication> action, Action rejected)
    {
        Run(ui =>
        {
            if (document != null && ui.ActiveUIDocument?.Document?.Equals(document) == true)
                action(ui);
            else rejected();
        });
    }

    public void Execute(UIApplication app)
    {
        while (true)
        {
            Action<UIApplication> action;
            lock (_gate)
            {
                if (_actions.Count == 0)
                {
                    _scheduled = false;
                    return;
                }
                action = _actions.Dequeue();
            }
            try
            {
                action(app);
            }
            catch (Exception ex)
            {
                NPlugin.Core.Log.Error(Loc.Get("Error_CommandFailed") + ex);
                TaskDialog.Show("N Plugin", Loc.Get("Error_CommandExecution") + ex.Message);
            }
        }
    }

    public string GetName()
    {
        return "NPluginActionRunner";
    }
}
