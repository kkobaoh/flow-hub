using FlowHub.Consumables.Domain;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 届ける消耗品の指名（ユーザーが画面から、装置へ届ける消耗品を選ぶ）。
/// 指名された消耗品は、その装置の不足を補うときに、先入れ先出しより先に使う。ほかの装置へは届けない。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>
    /// 届ける消耗品を指名する。ステーションにある、要確認でない新品で、届ける予約も出庫の頼みも指名もないものに限る（登録されていないものも、指名できないものとして断る）。
    /// </summary>
    public DesignationResult Designate(DeviceSerialNumber device, ConsumableId id, OperatorName by) =>
        Locked(() =>
        {
            ArgumentNullException.ThrowIfNull(by);
            Layout(device);
            if (!_ledger.Designate(id, device))
            {
                return DesignationResult.NotDesignatable;
            }

            Record(id, [new Designated(by, device)]);
            return DesignationResult.Designated;
        });

    /// <summary>指名を取り消す。割り当て前かどうかは、搬送の要求を持つ搬送計画が確かめてから呼ぶ。</summary>
    public void CancelDesignation(ConsumableId id, OperatorName by) =>
        Locked(() =>
        {
            ArgumentNullException.ThrowIfNull(by);
            if (_ledger.CancelDesignation(id, out var device))
            {
                Record(id, [new DesignationCanceled(by, device)]);
            }
        });

    /// <summary>指名されているか（条件に合わなくなった指名は外れている）。</summary>
    public bool IsDesignated(ConsumableId id) =>
        Locked(() =>
        {
            ForgetInvalidDesignations();
            return _ledger.IsDesignated(id);
        });

    /// <summary>
    /// その装置へ届けるように指名された、その品種の消耗品のうち、予約していないもの（入庫した順）。
    /// </summary>
    public IReadOnlyList<ConsumableId> GetDesignated(DeviceSerialNumber device, VarietyId variety) =>
        Locked(() =>
        {
            ForgetInvalidDesignations();
            return _ledger.DesignatedFor(device, variety);
        });

    /// <summary>
    /// ステーションにある、要確認でない新品で、出庫を頼んでいないもの（届けられるもの）か。
    /// </summary>
    private bool IsDeliverable(ConsumableItem consumable) => _ledger.IsDeliverable(consumable);

    /// <summary>
    /// 条件に合わなくなった（積み込んだ、出庫した、要確認になったなど）指名を外す。
    /// </summary>
    private void ForgetInvalidDesignations() => _ledger.ForgetInvalidDesignations();
}
