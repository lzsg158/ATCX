using ATCX.Core.Domain;

namespace ATCX.Core.Continuity;

public sealed partial class FlightAutomation
{
    private const int MaxSeatRetries = 2;
    private static readonly TimeSpan SeatRetryDelay = TimeSpan.FromSeconds(10);
    private InterruptedOffer? announcedInterruption;
    private (long Id, FlightPhase Phase, ControllerPosition Target) retriedOffer;
    private int seatRetries;

    // Serialized with Tick/Receive/Observe. Never synthesize acceptance, replay
    // an old workflow, or compete with the sector coordinator's own proposals.
    private void RecoverHandoff(bool managed, DateTimeOffset now, Language language, ref string message)
    {
        if (Handoffs.Interrupted is not { } failure) return;
        if (managed || failure.Phase != Session.Phase ||
            !SeatHandoff.Permitted(Handoffs.Owner, failure.Target, Session.Phase))
        {
            Handoffs.ForgetInterruption();
            return;
        }

        // A new explicit offer starts a fresh budget. Blocked ticks do not spend it.
        if (retriedOffer != (Handoffs.Id, failure.Phase, failure.Target)) seatRetries = 0;
        bool zh = language == Language.ChineseMandarin;
        if (!ReferenceEquals(announcedInterruption, failure))
        {
            announcedInterruption = failure;
            message += failure.Cause switch
            {
                HandoffInterruption.Rejected => zh ? " 移交被拒绝。" : " Handoff rejected.",
                HandoffInterruption.Expired => zh ? " 移交超时。" : " Handoff expired.",
                HandoffInterruption.Disconnected => zh ? " 通信中断，移交暂停。" : " Link lost; handoff paused.",
                _ => zh ? " 许可未结，移交暂停。" : " Outstanding clearance; handoff paused."
            };
            if (seatRetries >= MaxSeatRetries)
            {
                Handoffs.ForgetInterruption();
                message += zh ? " 重试次数已用尽，原席位保持管制，请人工协调。" :
                    " Retry limit reached. Original owner retained; coordinate manually.";
                return;
            }
            message += zh ? " 原席位保持管制，条件允许后将重新协调。" :
                " Original owner retained. Will retry when conditions permit.";
        }

        if (now - failure.At < SeatRetryDelay || Clearances.BlocksHandoff ||
            Session.Unable || Session.IsHolding || !Offer(failure.Target, now)) return;
        retriedOffer = (Handoffs.Id, failure.Phase, failure.Target);
        seatRetries++;
        message += zh ? $" 已重新发起移交（{seatRetries}/{MaxSeatRetries}），等待对方接受并完成，原席位保持管制。" :
            $" Handoff re-offered to {failure.Target} ({seatRetries}/{MaxSeatRetries}). " +
            "Original owner retained pending acceptance and completion.";
    }
}
