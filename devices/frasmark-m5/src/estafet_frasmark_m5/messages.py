"""Changes the messages of the API into the objects of this program, and back."""

import re
from typing import Any

from asyncua import ua

from estafet_frasmark_m5.jobs import Job, JobOrder, Reason, Refusal, State

# The library makes these types while it reads the official definitions, so mypy cannot know them.
_TYPES: Any = ua

PROGRAM = "Program"
_ACCEPTED_AT = "AcceptedAt"
_ENDED_AT = "EndedAt"
_REASON = "ReasonForStateChange"  # the name comes from OPC 40001-3

NO_ERROR = 1 << 0
_NOT_ACCEPTED = 1 << 4
INVALID_REQUEST = 1 << 32
UNKNOWN_JOB = 1 << 1

# The standard leaves the bits from 33 on free.
_REASON_BITS = {
    Reason.BUSY: 1 << 33,
    Reason.NO_PART: 1 << 34,
    Reason.UNKNOWN_PROGRAM: 1 << 35,
    Reason.UNAVAILABLE: 1 << 36,
}

# The states of the job order of OPC 10031-4, with their numbers.
_STATES = {
    State.ACCEPTED: ("AllowedToStart", 2),
    State.RUNNING: ("Running", 3),
    State.DONE: ("Ended", 5),
    State.FAILED: ("Aborted", 6),
}

_ORDER_NUMBER = re.compile(r"[1-9][0-9]{0,9}")
_HIGHEST_NUMBER = 2**31 - 1


def read_number(job_order_id: object) -> int | None:
    """Return the order number of a job order ID, or None when it is not a number of this API."""
    if not isinstance(job_order_id, str) or _ORDER_NUMBER.fullmatch(job_order_id) is None:
        return None
    number = int(job_order_id)
    return number if number <= _HIGHEST_NUMBER else None


def read_order(message: object) -> JobOrder | None:
    """Return the job order in a message, or None when the message is not valid."""
    if not isinstance(message, _TYPES.ISA95JobOrderDataType):
        return None
    number = read_number(message.JobOrderID)
    programs = [entry.Value for entry in message.JobOrderParameters or () if entry.ID == PROGRAM]
    materials: Any = message.MaterialRequirements or ()
    if number is None or len(programs) != 1 or len(materials) != 1:
        return None
    program: ua.Variant = programs[0]
    part = materials[0].MaterialLotID
    if program.VariantType != ua.VariantType.UInt32 or program.is_array or not part:
        return None
    return JobOrder(number, part, program.Value)


def refusal_status(refusal: Refusal) -> int:
    """Return the bits that say why the machine refuses a job order."""
    return _NOT_ACCEPTED | _REASON_BITS[refusal.reason]


def response(job: Job) -> object:
    """Return the message with the state of a job."""
    number = str(job.order.number)
    data = [_parameter(_ACCEPTED_AT, job.accepted_at, ua.VariantType.Double)]
    if job.ended_at is not None:
        data.append(_parameter(_ENDED_AT, job.ended_at, ua.VariantType.Double))
    if job.failure:
        text = ua.LocalizedText(job.failure)
        data.append(_parameter(_REASON, text, ua.VariantType.LocalizedText))
    return _TYPES.ISA95JobResponseDataType(
        JobResponseID=number, JobOrderID=number, JobState=_state(job), JobResponseData=data
    )


def no_response() -> object:
    """Return the message for a job that the machine does not know."""
    return _TYPES.ISA95JobResponseDataType(JobResponseID="", JobOrderID="", JobState=[])


def order_and_state(job: Job) -> object:
    """Return the message with a job order and its state, for the list of the open jobs."""
    order = _TYPES.ISA95JobOrderDataType(
        JobOrderID=str(job.order.number),
        JobOrderParameters=[_parameter(PROGRAM, job.order.program, ua.VariantType.UInt32)],
        MaterialRequirements=[_TYPES.ISA95MaterialDataType(MaterialLotID=job.order.part)],
    )
    return _TYPES.ISA95JobOrderAndStateDataType(JobOrder=order, State=_state(job))


def state_number(state: State) -> int:
    """Return the number of a state in the standard."""
    return _STATES[state][1]


def _state(job: Job) -> list[object]:
    text, number = _STATES[job.state]
    return [_TYPES.ISA95StateDataType(ua.RelativePath(), ua.LocalizedText(text), number)]


def _parameter(name: str, value: object, kind: ua.VariantType) -> object:
    return _TYPES.ISA95ParameterDataType(ID=name, Value=ua.Variant(value, kind))
