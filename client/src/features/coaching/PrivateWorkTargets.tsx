import { useId } from 'react'

export function PrivateWorkTargets({ value, onChange, disabled }: {
  value: boolean | null; onChange: (value: boolean | null) => void; disabled: boolean
}) {
  const id = useId()
  return <fieldset className="field">
    <legend className="field-label">Did you complete the work reps on target?</legend>
    <div className="pills" role="radiogroup">
      {([{ value: true, label: 'Yes, all work reps' }, { value: false, label: 'Not all work reps' }, { value: null, label: 'Not sure' }] as const).map(choice =>
        <label className="pill" key={choice.label}><input type="radio" name={`${id}-targets`} checked={value === choice.value}
          onChange={() => onChange(choice.value)} disabled={disabled} />{choice.label}</label>)}
    </div>
    <p className="field-help">Judge the work reps only. Easy recoveries are fine. Your answer and effort rating help your private coach progress, hold or ease the next workout.</p>
  </fieldset>
}
