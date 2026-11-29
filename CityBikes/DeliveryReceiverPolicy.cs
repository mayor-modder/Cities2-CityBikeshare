using System;
using System.Collections.Generic;
namespace Bikeshareprototype;
internal sealed class DeliveryReceiverCandidate
{
    public readonly string Id;
    public readonly int Slots;
    public readonly float There,Back,Fill;
    public readonly bool DonorStock;
    public DeliveryReceiverCandidate(string id,int slots,float there,float back,float fill,bool donorStock=false)
    {Id=id;Slots=slots;There=there;Back=back;Fill=fill;DonorStock=donorStock;}
}
internal sealed class DeliveryReceiverChoice
{
    public string? Receiver;
    public bool Pending,Wider;
}
internal static class DeliveryReceiverPolicy
{
    internal static DeliveryReceiverChoice ChoosePage(DistributionTour tour,IReadOnlyList<DeliveryReceiverCandidate> candidates,
        int cargo,float travelled,uint frame)
    {
        var choice=Choose(candidates,tour.DestinationEpoch,cargo,travelled,tour.TripBudget,tour.FallbackDistance,tour.LocalRound,
            tour.SearchingWiderDelivery,waitForOriginal:!tour.DeliveryReceivers.WaitExpired(frame));
        if(choice.Receiver!=null)
        {
            tour.DeliveryReceivers.Reset();
            tour.SearchingWiderDelivery=false;
            return choice;
        }
        var receiverCount = tour.DeliveryReceivers.Count;
        choice.Pending=tour.DeliveryReceivers.AfterAttempt(choice.Pending,frame);
        if(!choice.Pending)
        {
            // Search all normal pages before starting the bounded fallback pass at page one.
            tour.SearchingWiderDelivery=receiverCount>0&&tour.LocalRound&&!tour.SearchingWiderDelivery;
            choice.Pending=tour.SearchingWiderDelivery;
        }
        return choice;
    }
    public static DeliveryReceiverChoice Choose(IReadOnlyList<DeliveryReceiverCandidate> candidates,string original,int cargo,float travelled,float budget,float fallback,bool local,bool wider=false,bool waitForOriginal=true)
    {
        if(cargo<=0)return new DeliveryReceiverChoice();
        // A planned shortage delivery owns its receiver until that receiver
        // actually becomes unavailable, unreachable or outside this tier's budget.
        foreach(var candidate in candidates)
        {
            if(candidate.Id!=original||!Eligible(candidate,cargo))continue;
            if(Pending(candidate,local,wider))
            {
                if(waitForOriginal)return new DeliveryReceiverChoice{Pending=true};
                continue;
            }
            if(Feasible(candidate,travelled,budget,fallback,local,wider))
                return new DeliveryReceiverChoice{Receiver=candidate.Id,Wider=wider};
        }
        DeliveryReceiverCandidate? best=null;var score=float.PositiveInfinity;var pending=false;
        foreach(var candidate in candidates)
        {
            if(!Eligible(candidate,cargo))continue;
            if(Pending(candidate,local,wider)){pending=true;continue;}
            if(!Feasible(candidate,travelled,budget,fallback,local,wider))continue;
            var value=candidate.There+candidate.Fill*200;
            if(value<score){best=candidate;score=value;}
        }
        if(best!=null)return new DeliveryReceiverChoice{Receiver=best.Id,Wider=wider};
        return new DeliveryReceiverChoice{Pending=pending};
    }
    private static bool Eligible(DeliveryReceiverCandidate candidate,int cargo)=>
        !candidate.DonorStock&&DistributionPolicy.CanReceiveLoad(cargo,candidate.Slots);
    private static bool Pending(DeliveryReceiverCandidate candidate,bool local,bool wider)=>
        float.IsNaN(candidate.There)||!float.IsInfinity(candidate.There)&&local&&!wider&&float.IsNaN(candidate.Back);
    private static bool Feasible(DeliveryReceiverCandidate candidate,float travelled,float budget,float fallback,bool local,bool wider)=>
        local?DistributionPolicy.WithinDeliveryBudget(candidate.There,candidate.Back,travelled,budget,fallback,wider):
        !float.IsNaN(candidate.There)&&!float.IsInfinity(candidate.There)&&candidate.There>=0;
}
