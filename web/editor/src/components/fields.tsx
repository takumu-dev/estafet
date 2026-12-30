import { useId, useState, type ReactElement } from "react";

interface Limits {
  readonly min?: number;
  readonly max?: number;
  readonly isWhole?: boolean;
}

interface NumberFieldProps extends Limits {
  label: string;
  unit?: string;
  value: number | undefined;
  step?: number;
  onChange: (value: number) => void;
  /** Gives the factory that the page has now back, when a later number is wrong. */
  onRestore: () => void;
  /** With it, the field can be empty. Then there is no limit. */
  onEmpty?: () => void;
}

/** What the user writes in a field now. */
interface Draft {
  readonly text: string;
  readonly isWrong: boolean;
  /** Gives the factory back that was there before the user started to write. */
  readonly restore: () => void;
}

/**
 * A number that changes the factory while the user writes it. With a wrong number, the factory is the one
 * from before. If not, 20 columns would become 2, because the user writes this digit first.
 */
export function NumberField(props: NumberFieldProps): ReactElement {
  const { label, unit, value, min, max, step = 1, onChange, onRestore, onEmpty } = props;
  // It is undefined when the user does not write in the field. The field then shows the factory.
  const [draft, setDraft] = useState<Draft>();
  const id = useId();
  const isWrong = draft?.isWrong ?? false;
  return (
    <div className="field">
      <label htmlFor={id}>
        {label}
        {unit !== undefined && <span className="quiet"> {unit}</span>}
      </label>
      <input
        id={id}
        type="number"
        value={draft?.text ?? value ?? ""}
        min={min}
        max={max}
        step={step}
        placeholder={onEmpty && "no limit"}
        aria-invalid={isWrong}
        aria-describedby={isWrong ? `${id}-rule` : undefined}
        onChange={({ currentTarget: input }) => {
          const restore = draft?.restore ?? onRestore;
          const isEmpty = input.value === "" && !input.validity.badInput;
          const isCorrect = isEmpty ? onEmpty !== undefined : isAllowed(input.valueAsNumber, props);
          setDraft({ text: input.value, isWrong: !isCorrect, restore });
          if (!isCorrect) {
            restore();
          } else if (isEmpty) {
            onEmpty?.();
          } else {
            onChange(input.valueAsNumber);
          }
        }}
        onBlur={() => {
          setDraft(undefined);
        }}
      />
      {isWrong && (
        <p className="field-rule" id={`${id}-rule`}>
          {numberRule(props)}
        </p>
      )}
    </div>
  );
}

function isAllowed(value: number, { min = -Infinity, max = Infinity, isWhole }: Limits): boolean {
  const isNumber = isWhole ? Number.isInteger(value) : Number.isFinite(value);
  return isNumber && value >= min && value <= max;
}

function numberRule({ min, max, isWhole }: Limits): string {
  const from = min === undefined ? "" : ` from ${String(min)}`;
  const to = max === undefined ? "" : ` to ${String(max)}`;
  return `Use a ${isWhole ? "whole " : ""}number${from}${to}.`;
}

/** The names of the factory file have this form. */
const namePattern = /^[a-z][a-z0-9-]{0,39}$/;

export function isName(text: string): boolean {
  return namePattern.test(text);
}

export const nameRule = "Use small letters, digits and hyphens. Start with a letter.";

function nameProblem(name: string, taken: readonly string[]): string | undefined {
  if (!isName(name)) {
    return nameRule;
  }
  return taken.includes(name) ? "This name is already in use." : undefined;
}

/** A name. The factory changes when the user leaves the field, because a part of a name is wrong. */
export function NameField({
  label,
  value,
  taken = [],
  onChange,
}: {
  label: string;
  value: string;
  /** The names that the user cannot select. */
  taken?: readonly string[];
  onChange: (value: string) => void;
}): ReactElement {
  const [draft, setDraft] = useState<string>();
  const id = useId();
  const problem = draft === undefined ? undefined : nameProblem(draft, taken);
  const isWrong = problem !== undefined;
  const commit = (): void => {
    if (draft !== undefined && draft !== value && !isWrong) {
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
          {problem}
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
