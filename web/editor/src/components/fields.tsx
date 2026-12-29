import { useId, useState, type ReactElement } from "react";

interface NumberFieldProps {
  label: string;
  unit?: string;
  value: number | undefined;
  min?: number;
  max?: number;
  step?: number;
  onChange: (value: number) => void;
  /** With it, the field can be empty. Then there is no limit. */
  onEmpty?: () => void;
}

/** A number that changes the factory while the user writes it. A wrong number changes nothing. */
export function NumberField(props: NumberFieldProps): ReactElement {
  const { label, unit, value, min, max, step = 1, onChange, onEmpty } = props;
  // It is undefined when the user does not write in the field. The field then shows the factory.
  const [draft, setDraft] = useState<string>();
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>
        {label}
        {unit !== undefined && <span className="quiet"> {unit}</span>}
      </label>
      <input
        id={id}
        type="number"
        value={draft ?? value ?? ""}
        min={min}
        max={max}
        step={step}
        placeholder={onEmpty && "no limit"}
        onChange={(event) => {
          const { value: text, valueAsNumber: next } = event.currentTarget;
          setDraft(text);
          if (Number.isFinite(next) && isInside(next, min, max)) {
            onChange(next);
          } else if (text === "" && !event.currentTarget.validity.badInput) {
            onEmpty?.();
          }
        }}
        onBlur={() => {
          setDraft(undefined);
        }}
      />
    </div>
  );
}

function isInside(value: number, min = -Infinity, max = Infinity): boolean {
  return value >= min && value <= max;
}

/** The names of the factory file have this form. */
const namePattern = /^[a-z][a-z0-9-]{0,39}$/;

export function isName(text: string): boolean {
  return namePattern.test(text);
}

export const nameRule = "Use small letters, digits and hyphens. Start with a letter.";

/** A name. The factory changes when the user leaves the field, because a part of a name is wrong. */
export function NameField({
  label,
  value,
  onChange,
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
}): ReactElement {
  const [draft, setDraft] = useState<string>();
  const id = useId();
  const isWrong = draft !== undefined && !isName(draft);
  const commit = (): void => {
    if (draft !== undefined && draft !== value && isName(draft)) {
      onChange(draft);
    }
    setDraft(undefined);
  };
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        value={draft ?? value}
        maxLength={40}
        spellCheck={false}
        autoComplete="off"
        aria-invalid={isWrong}
        aria-describedby={isWrong ? `${id}-rule` : undefined}
        onChange={(event) => {
          setDraft(event.currentTarget.value);
        }}
        onBlur={commit}
        onKeyDown={(event) => {
          if (event.key === "Enter") {
            commit();
          }
        }}
      />
      {isWrong && (
        <p className="field-rule" id={`${id}-rule`}>
          {nameRule}
        </p>
      )}
    </div>
  );
}

export interface Option {
  readonly value: string;
  readonly text: string;
}

export function SelectField({
  label,
  value,
  options,
  onChange,
}: {
  label: string;
  value: string;
  options: readonly Option[];
  onChange: (value: string) => void;
}): ReactElement {
  const id = useId();
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <select
        id={id}
        value={value}
        onChange={(event) => {
          onChange(event.currentTarget.value);
        }}
      >
        {options.map((option) => (
          <option key={option.value} value={option.value}>
            {option.text}
          </option>
        ))}
      </select>
    </div>
  );
}
