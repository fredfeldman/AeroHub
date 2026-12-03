import type { NormalizedAviationMessage } from '../../types.ts'

export function DatalinkDetail({ message }: { message: NormalizedAviationMessage }) {
  const datalink = message.datalink

  if (!datalink) {
    return null
  }

  return (
    <section className="detail-section" aria-label="Datalink details">
      <h3>{datalink.applicationType} Detail</h3>
      <dl className="metrics compact">
        <div>
          <dt>Direction</dt>
          <dd>{datalink.direction}</dd>
        </div>
        <div>
          <dt>Reference</dt>
          <dd>{datalink.messageReference ?? 'n/a'}</dd>
        </div>
        <div>
          <dt>Ack</dt>
          <dd>{datalink.acknowledgementState ?? 'n/a'}</dd>
        </div>
        <div>
          <dt>Category</dt>
          <dd>{datalink.category}</dd>
        </div>
      </dl>
      {message.satcom ? (
        <dl className="metrics compact satcom-detail">
          <div>
            <dt>Satellite</dt>
            <dd>{message.satcom.satellite ?? 'n/a'}</dd>
          </div>
          <div>
            <dt>Channel</dt>
            <dd>{message.satcom.channel ?? 'n/a'}</dd>
          </div>
          <div>
            <dt>Bearer</dt>
            <dd>{message.satcom.bearer ?? 'n/a'}</dd>
          </div>
          <div>
            <dt>Reassembly</dt>
            <dd>{message.satcom.reassemblyState}</dd>
          </div>
        </dl>
      ) : null}
    </section>
  )
}
