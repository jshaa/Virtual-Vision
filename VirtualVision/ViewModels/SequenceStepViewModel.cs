using CommunityToolkit.Mvvm.ComponentModel;
using VirtualVision.Core.Sequence;

namespace VirtualVision.ViewModels
{
    /// <summary>One lamp on the dashboard's sequence-progress row.</summary>
    public sealed class SequenceStepViewModel : ObservableObject
    {
        private StepStatus _status;

        public SequenceStepId StepId { get; private set; }
        public string DisplayName { get; private set; }

        public StepStatus Status
        {
            get { return _status; }
            set { SetProperty(ref _status, value); }
        }

        public SequenceStepViewModel(SequenceStepId stepId)
        {
            StepId = stepId;
            DisplayName = DisplayNameFor(stepId);
            _status = StepStatus.Pending;
        }

        private static string DisplayNameFor(SequenceStepId step)
        {
            switch (step)
            {
                case SequenceStepId.PickingReady:
                    return "피킹 준비";
                case SequenceStepId.CalcData:
                    return "데이터 연산 송신";
                case SequenceStepId.TrackingStart:
                    return "추적 시작 송신";
                case SequenceStepId.TrackingDone:
                    return "추적 완료";
                case SequenceStepId.PlaceDone:
                    return "배치 완료";
                default:
                    return step.ToString();
            }
        }
    }
}
