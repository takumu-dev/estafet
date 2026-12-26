"""The OPC UA server of the machine. It has the objects in api/cnc-opcua/README.md."""

from collections import deque
from collections.abc import Awaitable, Callable, Iterable
from dataclasses import dataclass
from importlib.resources import as_file, files
from typing import Protocol, Self

from asyncua import ua
from asyncua.common.instantiate_util import instantiate
from asyncua.common.node import Node
from asyncua.server.server import Server
from asyncua.ua.status_codes import StatusCodes

from estafet_cnc_opcua import messages
from estafet_cnc_opcua.jobs import Job, JobOrder, Refusal, State

# The official definitions. Each file needs the types of the files before it.
_NODESETS = (
    "Opc.Ua.Di.NodeSet2.xml",
    "Opc.Ua.IA.NodeSet2.xml",
    "opc.ua.isa95-jobcontrol.nodeset2.xml",
    "Opc.Ua.Machinery.NodeSet2.xml",
    "Opc.Ua.Machinery.Jobs.Nodeset2.xml",
    "Opc.Ua.MachineTool.NodeSet2.xml",
)
_DEVICES = "http://opcfoundation.org/UA/DI/"
_JOB_CONTROL = "http://opcfoundation.org/UA/ISA95-JOBCONTROL_V2/"
_MACHINERY = "http://opcfoundation.org/UA/Machinery/"
_JOBS = "http://opcfoundation.org/UA/Machinery/Jobs/"
_MACHINE_TOOL = "http://opcfoundation.org/UA/MachineTool/"

# The numbers of the nodes in these files.
_MACHINES_FOLDER = 1001
_MACHINE_TOOL_TYPE = 13
_PROGRAM_STATE_TYPE = 15
_JOB_MANAGEMENT_TYPE = 1003
_STORE_AND_START = 7004
_RESPONSE_BY_ID = 7002
_RESPONSES_BY_STATE = 7014
_JOB_RESPONSE_LIST = 6050

# The paths of the changing objects in the machine.
_ACTIVE_PROGRAM = "Production.ActiveProgram"
_JOB_MANAGEMENT = "MachineryBuildingBlocks.JobManagement"
_CONTROL = f"{_JOB_MANAGEMENT}.JobOrderControl"
_RESULTS = f"{_JOB_MANAGEMENT}.JobOrderResults"

_AUTOMATIC = 1  # the operation mode of OPC 40501-1
_SHOWN_JOBS = 10

# The machine has no rules for these fields of a job order, so their lists are empty.
_FREE_CHOICES = (
    "EquipmentID",
    "MaterialClassID",
    "MaterialDefinitionID",
    "PersonnelID",
    "PhysicalAssetID",
)

# The states of the active program of OPC 40501-1, with their numbers.
_PROGRAM_STATES = {
    State.ACCEPTED: ("Initializing", 0),
    State.RUNNING: ("Running", 1),
    State.DONE: ("Ended", 3),
    State.FAILED: ("Aborted", 4),
}


@dataclass(frozen=True, slots=True)
class Identity:
    """What the machine says about itself."""

    name: str
    vendor: str
    model: str


class JobControl(Protocol):
    """Does the calls of the API."""

    async def start(self, order: JobOrder) -> Job | Refusal:
        """Start a job. A known number does not start the work again."""

    def all(self) -> tuple[Job, ...]:
        """Return all jobs of the run."""


class MachineServer:
    """Shows one machine and its jobs."""

    def __init__(self, server: Server, namespaces: dict[str, int], name: str) -> None:
        """Use `create`, because the objects of the machine are also necessary."""
        self._server = server
        self._namespaces = namespaces
        self._name = name
        self._own = namespaces[_own_namespace(name)]
        # The program reads all jobs of the run from JobControl. A client needs only the last ones.
        self._last_jobs: deque[Job] = deque(maxlen=_SHOWN_JOBS)

    @classmethod
    async def create(cls, identity: Identity, url: str) -> Self:
        """Make the server and its machine. It does not listen before `start`."""
        server = Server()
        await server.init()
        server.set_endpoint(url)
        server.set_server_name(identity.name)
        # Only the programs of the run can reach the server. See api/cnc-opcua/README.md.
        server.set_security_policy([ua.SecurityPolicyType.NoSecurity])
        server.set_identity_tokens([ua.AnonymousIdentityToken])
        with as_file(files("estafet_cnc_opcua") / "nodesets") as folder:
            for name in _NODESETS:
                await server.import_xml(folder / name)
        await server.register_namespace(_own_namespace(identity.name))
        namespaces = {uri: i for i, uri in enumerate(await server.get_namespace_array())}
        machine = cls(server, namespaces, identity.name)
        await machine._add_machine(identity)
        await machine._add_job_management()
        return machine

    async def start(self, jobs: JobControl) -> None:
        """Listen for clients, and give their calls to `jobs`."""

        async def store_and_start(
            _parent: ua.NodeId, order: ua.Variant, _comment: ua.Variant
        ) -> list[ua.Variant]:
            job_order = messages.read_order(order.Value)
            if job_order is None:
                return [_status(messages.INVALID_REQUEST)]
            answer = await jobs.start(job_order)
            if isinstance(answer, Refusal):
                return [_status(messages.refusal_status(answer))]
            return [_status(messages.NO_ERROR)]

        def response_by_id(_parent: ua.NodeId, job_order_id: ua.Variant) -> list[ua.Variant]:
            for job in jobs.all():
                if str(job.order.number) == job_order_id.Value:
                    return [_structure(messages.response(job)), _status(messages.NO_ERROR)]
            return [_structure(messages.no_response()), _status(messages.UNKNOWN_JOB)]

        def responses_by_state(_parent: ua.NodeId, states: ua.Variant) -> list[ua.Variant]:
            numbers = {state.StateNumber for state in states.Value or ()}
            found = [job for job in jobs.all() if messages.state_number(job.state) in numbers]
            return [_structures(map(messages.response, found)), _status(messages.NO_ERROR)]

        self._link(f"{_CONTROL}.StoreAndStart", _STORE_AND_START, store_and_start)
        by_id = f"{_RESULTS}.RequestJobResponseByJobOrderID"
        by_state = f"{_RESULTS}.RequestJobResponseByJobOrderState"
        self._link(by_id, _RESPONSE_BY_ID, response_by_id)
        self._link(by_state, _RESPONSES_BY_STATE, responses_by_state)
        await self._server.start()

    async def stop(self) -> None:
        """Close all connections."""
        await self._server.stop()

    async def show(self, job: Job) -> None:
        """Show the new state of a job."""
        if self._last_jobs and self._last_jobs[-1].order.number == job.order.number:
            self._last_jobs.pop()
        self._last_jobs.append(job)
        await self._show_program(job.order.program, job.state)
        await self._write_all(f"{_CONTROL}.JobOrderList", [messages.order_and_state(job)])
        # A client that sees the new state also sees the other new values.
        await self._write_all(
            f"{_RESULTS}.JobOrderResponseList", map(messages.response, self._last_jobs)
        )

    async def _add_machine(self, identity: Identity) -> None:
        machines = self._type(_MACHINERY, _MACHINES_FOLDER)
        machine = await machines.add_object_with_id(
            ua.NodeId(self._name, self._own),
            ua.QualifiedName(self._name, self._own),
            objecttype=self._type(_MACHINE_TOOL, _MACHINE_TOOL_TYPE).nodeid,
            instantiate_optional=False,
        )
        await self._node("Identification").add_property_with_id(
            self._id("Identification.Model"),
            ua.QualifiedName("Model", self._namespaces[_DEVICES]),
            ua.Variant(ua.LocalizedText(identity.model), ua.VariantType.LocalizedText),
        )
        await machine.add_folder_with_id(
            self._id("MachineryBuildingBlocks"),
            ua.QualifiedName("MachineryBuildingBlocks", self._namespaces[_MACHINERY]),
        )
        serial_number = f"{identity.model}-{identity.name}"
        await self._write("Identification.Manufacturer", ua.LocalizedText(identity.vendor))
        await self._write("Identification.SerialNumber", serial_number)
        await self._write(
            "Identification.ProductInstanceUri",
            f"urn:estafet:{serial_number}",
        )
        await self._write("Monitoring.MachineTool.OperationMode", _AUTOMATIC, ua.VariantType.Int32)
        await self._show_program(0, State.ACCEPTED)

    async def _add_job_management(self) -> None:
        await self._node("MachineryBuildingBlocks").add_object_with_id(
            self._id(_JOB_MANAGEMENT),
            ua.QualifiedName("JobManagement", self._namespaces[_JOBS]),
            objecttype=self._type(_JOBS, _JOB_MANAGEMENT_TYPE).nodeid,
            instantiate_optional=False,
        )
        # These two are optional in the standard, so the library does not make them.
        for parent, number, name in (
            (_CONTROL, _STORE_AND_START, "StoreAndStart"),
            (_RESULTS, _JOB_RESPONSE_LIST, "JobOrderResponseList"),
        ):
            await instantiate(
                self._node(parent),
                self._type(_JOB_CONTROL, number),
                nodeid=self._id(f"{parent}.{name}"),
            )
        await self._write(f"{_CONTROL}.MaxDownloadableJobOrders", 1, ua.VariantType.UInt16)
        for name in _FREE_CHOICES:
            await self._write(f"{_CONTROL}.{name}", [], ua.VariantType.String)
        for path in (
            f"{_CONTROL}.JobOrderList",
            f"{_CONTROL}.WorkMaster",
            f"{_RESULTS}.JobOrderResponseList",
        ):
            await self._write_all(path, [])
        # OPC 10031-4 says this: only the entries of the list have a state.
        bad = ua.DataValue(StatusCode=ua.StatusCode(StatusCodes.BadStateNotActive))
        await self._node(f"{_CONTROL}.CurrentState").write_data_value(bad)
        await self._node(f"{_CONTROL}.CurrentState.Id").write_data_value(bad)

    async def _show_program(self, number: int, state: State) -> None:
        text, state_number = _PROGRAM_STATES[state]
        states = self._type(_MACHINE_TOOL, _PROGRAM_STATE_TYPE)
        node = await states.get_child_from_string(f"{self._namespaces[_MACHINE_TOOL]}:{text}")
        current = f"{_ACTIVE_PROGRAM}.State.CurrentState"
        name = f"Program {number}" if number else ""
        await self._write(f"{_ACTIVE_PROGRAM}.Name", name)
        await self._write(f"{_ACTIVE_PROGRAM}.NumberInList", number, ua.VariantType.UInt16)
        await self._write(f"{current}.Id", node.nodeid)
        await self._write(f"{current}.Number", state_number, ua.VariantType.UInt32)
        await self._write(current, ua.LocalizedText(text))

    def _link(
        self,
        path: str,
        number: int,
        function: Callable[..., list[ua.Variant]] | Callable[..., Awaitable[list[ua.Variant]]],
    ) -> None:
        self._server.link_method(self._node(path), function)
        # OPC 10000-4 also permits a call of the method of the type, and the generated clients of
        # some libraries do this. The server has only one machine, so the call has no other meaning.
        self._server.link_method(self._type(_JOB_CONTROL, number), function)

    async def _write(self, path: str, value: object, kind: ua.VariantType | None = None) -> None:
        await self._node(path).write_value(value, kind)

    async def _write_all(self, path: str, structures: Iterable[object]) -> None:
        await self._write(path, list(structures), ua.VariantType.ExtensionObject)

    def _node(self, path: str) -> Node:
        return self._server.get_node(self._id(path))

    def _id(self, path: str) -> ua.NodeId:
        """Return the ID of an object in the machine. The library makes the same IDs."""
        return ua.NodeId(f"{self._name}.{path}", self._own)

    def _type(self, namespace: str, number: int) -> Node:
        return self._server.get_node(ua.NodeId(number, self._namespaces[namespace]))


def _own_namespace(name: str) -> str:
    return f"urn:estafet:{name}"


def _status(bits: int) -> ua.Variant:
    return ua.Variant(bits, ua.VariantType.UInt64)


def _structure(value: object) -> ua.Variant:
    return ua.Variant(value, ua.VariantType.ExtensionObject)


def _structures(values: Iterable[object]) -> ua.Variant:
    return ua.Variant.array(ua.VariantType.ExtensionObject, list(values))
