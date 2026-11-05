using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Logging;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Sequence.States;
using VirtualVision.Core.Sessions;
using VirtualVision.Core.Watchdog;

namespace VirtualVision.Core.Sequence
{
    /// <summary>
    /// Hosts and drives the hardcoded example sequence. Subscribes to InboundMessageReceivedMessage;
    /// intercepts the abort-sentinel centrally (before delegating to the current state) so no individual
    /// state needs to duplicate that check. Implements ISequenceWatchdogTarget so WatchdogService can
    /// fail-fast it on timeout without depending on the concrete sequence.
    /// </summary>
    public sealed class SequenceStateMachine : ISequenceWatchdogTarget
    {
        private readonly SequenceContext _context;
        private readonly IMessenger _messenger;
        private readonly SequenceOptions _options;
        private readonly SimulationOptions _simulation;
        private CancellationTokenSource _cycleCts = new CancellationTokenSource();

        public ISequenceState CurrentState { get; private set; }
        public DateTimeOffset CurrentStepStartedUtc { get; private set; }

        public SequenceStateMachine(
            IMessenger messenger,
            SessionManager sessionManager,
            SequenceOptions options,
            SimulationOptions simulation,
            TimeProvider timeProvider)
        {
            _messenger = messenger;
            _options = options;
            _simulation = simulation;
            _context = new SequenceContext(messenger, sessionManager, options, simulation, timeProvider);
            _context.CycleToken = _cycleCts.Token;
            CurrentState = new PickingReadyState();

            messenger.Register<SequenceStateMachine, InboundMessageReceivedMessage>(this, (recipient, message) =>
            {
#pragma warning disable 4014
                recipient.OnInboundMessageAsync(message);
#pragma warning restore 4014
            });
        }

        public bool IsActive
        {
            get { return !(CurrentState is PickingReadyState); }
        }

        public DateTimeOffset CycleStartedUtc
        {
            get { return _context.CycleStartedUtc; }
        }

        /// <summary>Triggers OnEnterAsync for the initial state so CurrentStepStartedUtc is set before the watchdog starts scanning.</summary>
        public Task StartAsync()
        {
            return TransitionToAsync(CurrentState);
        }

        private async Task OnInboundMessageAsync(InboundMessageReceivedMessage message)
        {
            if (message.EquipmentId != _options.PrimaryEquipmentId)
            {
                return;
            }

            // Replies go to the primary session, so only that session may drive the sequence (B7).
            var primary = _context.SessionManager.GetPrimarySession(_options.PrimaryEquipmentId);
            if (primary == null || primary.Id != message.SessionId)
            {
                return;
            }

            try
            {
                if (message.RawLine == _simulation.AbortSentinel)
                {
                    await AbortToInitialAsync("센티널 값 수신: " + message.RawLine).ConfigureAwait(false);
                    return;
                }

                var next = await CurrentState.HandleAsync(_context, message.RawLine).ConfigureAwait(false);
                if (next != null)
                {
                    await TransitionToAsync(next).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // The cycle was aborted while a state was delaying; AbortToInitialAsync already reset everything.
            }
            catch (Exception ex)
            {
                PublishSystem("시퀀스 처리 오류: " + ex.Message);
            }
        }

        private async Task TransitionToAsync(ISequenceState newState)
        {
            var token = _context.CycleToken;
            CurrentState = newState;
            CurrentStepStartedUtc = _context.TimeProvider.GetUtcNow();
            var auto = await newState.OnEnterAsync(_context).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                return; // superseded by an abort while OnEnterAsync was running (B3)
            }

            if (auto != null)
            {
                await TransitionToAsync(auto).ConfigureAwait(false);
            }
        }

        /// <summary>Sentinel-abort: an in-band protocol reset. Leaves the socket open - only timeouts/heartbeat close it.</summary>
        private async Task AbortToInitialAsync(string reason)
        {
            _cycleCts.Cancel();
            _cycleCts.Dispose();
            _cycleCts = new CancellationTokenSource();
            _context.CycleToken = _cycleCts.Token;

            foreach (var step in _context.StepStatuses.Where(kv => kv.Value == StepStatus.InProgress).Select(kv => kv.Key).ToList())
            {
                _context.SetStepStatus(step, StepStatus.NG);
            }

            PublishSystem("시퀀스 중단 및 초기화: " + reason);
            await TransitionToAsync(new PickingReadyState()).ConfigureAwait(false);
        }

        /// <summary>Called by WatchdogService on cumulative/step timeout. Unlike sentinel-abort, this closes the session.</summary>
        public async Task FailFastAsync(string reason)
        {
            var session = _context.SessionManager.GetPrimarySession(_options.PrimaryEquipmentId);
            if (session != null)
            {
                session.Close("Fail-Fast: " + reason);
            }

            await AbortToInitialAsync("Fail-Fast: " + reason).ConfigureAwait(false);
        }

        private void PublishSystem(string text)
        {
            _messenger.Send(new CommLogEntryMessage(new LogEntry(_context.TimeProvider.GetUtcNow(), "SYSTEM", LogDirection.System, text)));
        }
    }
}
