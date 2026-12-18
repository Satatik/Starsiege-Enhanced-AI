"""Execute actual shield script offline in a deliberately restricted CS evaluator.

This checks policy/math/state with fixture native adapters. It is not an engine
parser or native action-delivery test, and never starts/attaches Starsiege.
"""
from pathlib import Path
import math
import re
import unittest

from test_ha4_install import functions

SOURCE = Path(__file__).resolve().parents[1] / 'mod/seai_shields.cs'


class Returned(Exception):
    def __init__(self, value):
        self.value = value


class Script:
    TOKEN = re.compile(r'\s+|//[^\n]*|"(?:\\.|[^"\\])*"|[$%][\w:]+|'
                       r'\d+(?:\.\d*)?|[A-Za-z_][\w:]*|'
                       r'&&|\|\||==|!=|<=|>=|\+\+|--|\+=|-=|\*=|/=|[{}()\[\],;=+*/<>!@-]')
    PRECEDENCE = {'||': 1, '&&': 2, '==': 3, '!=': 3, '<': 4, '>': 4,
                  '<=': 4, '>=': 4, '@': 5, '+': 6, '-': 6, '*': 7, '/': 7}

    def __init__(self, text):
        self.tokens = []
        position = 0
        for match in self.TOKEN.finditer(text):
            if match.start() != position:
                raise ValueError('Unsupported source at ' + repr(text[position:match.start()]))
            token = match[0]
            if not token.isspace() and not token.startswith('//'):
                self.tokens.append(token)
            position = match.end()
        if position != len(text):
            raise ValueError('Unsupported source tail')
        self.position = 0
        self.functions = {}
        self.globals = {}
        self.native = {}
        while self.peek() is not None:
            self.take('function')
            name = self.take()
            self.take('(')
            args = []
            if self.peek() != ')':
                while True:
                    args.append(self.take())
                    if self.peek() != ',':
                        break
                    self.take(',')
            self.take(')')
            body = self.statement()
            if name in self.functions:
                raise ValueError('Duplicate function ' + name)
            self.functions[name] = args, body

    def peek(self):
        return self.tokens[self.position] if self.position < len(self.tokens) else None

    def take(self, expected=None):
        value = self.peek()
        if value is None or (expected is not None and value != expected):
            raise ValueError(f'Expected {expected}, got {value}, token {self.position}')
        self.position += 1
        return value

    def expression(self, minimum=0):
        token = self.take()
        if token in ('!', '-', '+'):
            left = ('unary', token, self.expression(8))
        elif token == '(':
            left = self.expression()
            self.take(')')
        elif token.startswith('"'):
            left = ('literal', token[1:-1])
        elif token[0].isdigit():
            left = ('literal', float(token) if '.' in token else int(token))
        elif token.startswith(('$', '%')):
            index = None
            if self.peek() == '[':
                self.take('[')
                index = self.expression()
                self.take(']')
            left = ('variable', token, index)
        elif self.peek() == '(':
            self.take('(')
            args = []
            if self.peek() != ')':
                while True:
                    args.append(self.expression())
                    if self.peek() != ',':
                        break
                    self.take(',')
            self.take(')')
            left = ('call', token, args)
        else:
            left = ('literal', {'true': True, 'false': False}.get(token.lower(), token))
        while self.peek() in self.PRECEDENCE and self.PRECEDENCE[self.peek()] >= minimum:
            operation = self.take()
            right = self.expression(self.PRECEDENCE[operation] + 1)
            left = ('binary', operation, left, right)
        return left

    def simple(self):
        expression = self.expression()
        if self.peek() in ('=', '+=', '-=', '*=', '/=', '++', '--'):
            operation = self.take()
            if expression[0] != 'variable':
                raise ValueError('Assignment to non-variable')
            value = ('literal', 1) if operation in ('++', '--') else self.expression()
            return ('assign', expression, operation, value)
        return ('expression', expression)

    def statement(self):
        token = self.peek()
        if token == '{':
            self.take('{')
            statements = []
            while self.peek() != '}':
                statements.append(self.statement())
            self.take('}')
            return ('block', statements)
        if token == 'if':
            self.take('if')
            self.take('(')
            condition = self.expression()
            self.take(')')
            yes = self.statement()
            no = None
            if self.peek() == 'else':
                self.take('else')
                no = self.statement()
            return ('if', condition, yes, no)
        if token == 'for':
            self.take('for')
            self.take('(')
            initial = self.simple()
            self.take(';')
            condition = self.expression()
            self.take(';')
            step = self.simple()
            self.take(')')
            return ('for', initial, condition, step, self.statement())
        if token == 'while':
            self.take('while')
            self.take('(')
            condition = self.expression()
            self.take(')')
            return ('while', condition, self.statement())
        if token == 'return':
            self.take('return')
            value = ('literal', None) if self.peek() == ';' else self.expression()
            self.take(';')
            return ('return', value)
        result = self.simple()
        self.take(';')
        return result

    def address(self, node, locals_):
        return (node[1], self.evaluate(node[2], locals_) if node[2] is not None else None)

    def evaluate(self, node, locals_):
        kind = node[0]
        if kind == 'literal':
            return node[1]
        if kind == 'variable':
            values = self.globals if node[1].startswith('$') else locals_
            return values.get(self.address(node, locals_), 0)
        if kind == 'call':
            return self.call(node[1], *(self.evaluate(arg, locals_) for arg in node[2]))
        if kind == 'unary':
            value = self.evaluate(node[2], locals_)
            return not value if node[1] == '!' else -value if node[1] == '-' else value
        if kind == 'binary':
            operation = node[1]
            left = self.evaluate(node[2], locals_)
            if operation == '&&':
                return bool(left) and bool(self.evaluate(node[3], locals_))
            if operation == '||':
                return bool(left) or bool(self.evaluate(node[3], locals_))
            right = self.evaluate(node[3], locals_)
            if operation == '+': return left + right
            if operation == '-': return left - right
            if operation == '*': return left * right
            if operation == '/': return left / right
            if operation == '<': return left < right
            if operation == '>': return left > right
            if operation == '<=': return left <= right
            if operation == '>=': return left >= right
            if operation == '==': return left == right
            if operation == '!=': return left != right
            if operation == '@': return str(left) + str(right)
        raise ValueError('Unsupported expression: ' + repr(node))

    def execute(self, statement, locals_):
        kind = statement[0]
        if kind == 'block':
            for child in statement[1]:
                self.execute(child, locals_)
        elif kind == 'expression':
            self.evaluate(statement[1], locals_)
        elif kind == 'assign':
            _, variable, operation, expression = statement
            values = self.globals if variable[1].startswith('$') else locals_
            address = self.address(variable, locals_)
            value = self.evaluate(expression, locals_)
            old = values.get(address, 0)
            if operation in ('+=', '++'): value = old + value
            if operation in ('-=', '--'): value = old - value
            if operation == '*=': value = old * value
            if operation == '/=': value = old / value
            values[address] = value
        elif kind == 'if':
            branch = statement[2] if self.evaluate(statement[1], locals_) else statement[3]
            if branch is not None:
                self.execute(branch, locals_)
        elif kind == 'for':
            self.execute(statement[1], locals_)
            iterations = 0
            while self.evaluate(statement[2], locals_):
                iterations += 1
                if iterations > 1000:
                    raise ValueError('Offline loop limit exceeded')
                self.execute(statement[4], locals_)
                self.execute(statement[3], locals_)
        elif kind == 'while':
            iterations = 0
            while self.evaluate(statement[1], locals_):
                iterations += 1
                if iterations > 1000:
                    raise ValueError('Offline loop limit exceeded')
                self.execute(statement[2], locals_)
        elif kind == 'return':
            raise Returned(self.evaluate(statement[1], locals_))
        else:
            raise ValueError('Unsupported statement')

    def call(self, name, *args):
        if name in self.native:
            return self.native[name](*args)
        parameters, body = self.functions[name]
        if len(parameters) != len(args):
            raise ValueError('Argument mismatch: ' + name)
        locals_ = {(name, None): value for name, value in zip(parameters, args)}
        try:
            self.execute(body, locals_)
        except Returned as result:
            return result.value
        return None

    def get(self, name, index=None):
        return self.globals.get((name, index), 0)

    def set(self, name, value, index=None):
        self.globals[name, index] = value


class ShieldPolicyTests(unittest.TestCase):
    def setUp(self):
        self.script = Script(SOURCE.read_text() + '\n' + functions(
            SOURCE.with_name('seai_campaign_probe.cs').read_bytes())['SEAIHA3::isDead'])
        self.script.set('$SEAIHA3::generation', 4)
        self.script.set('$SEAIConfig::ShieldFocus', 0.6)
        self.script.set('$SEAIConfig::ShieldManagement', True)
        self.script.set('$SEAIConfig::Mode', 'enhanced')
        self.script.set('$SEAI::active', True)
        self.clock(0)
        self.valid = {1: True, 2: True, 3: True}
        self.components = {101: [840], 102: [840], 103: [840]}
        self.positions = {101: (0, 0, 0), 102: (0, 0, 0), 103: (0, 0, 0), 200: (0, 100, 0), 201: (0, -100, 0)}
        self.actual = {101: 0, 102: 0, 103: 0}
        self.issues = []
        self.logs = []
        self.script.native.update({
            'SEAIWorld::valid': lambda slot: self.valid.get(slot, False),
            'SEAIHA3::validContext': lambda: True,
            'getComponentCount': lambda ident: len(self.components.get(ident, [])),
            'getComponentId': lambda ident, index: self.components[ident][index],
            'isObject': lambda ident: ident in self.positions,
            'getPosition': lambda ident, axis: self.positions[ident][{'x': 0, 'y': 1, 'rot': 2}[axis]],
            'getTeam': lambda ident: 1 if ident in (101, 102, 103) else 2,
            'getShieldDirStr': lambda ident: self.actual[ident],
            'SEAIWorld::apply': self.apply,
            'SEAI::log': self.logs.append,
        })
        for slot in (1, 2, 3):
            self.script.set('$SEAI::id', 100 + slot, slot)
            self.call('reset', slot)

    def apply(self, slot, action, value):
        if not self.valid.get(slot) or self.script.get('$SEAIConfig::Mode') == 'shadow':
            return False
        self.issues.append((slot, action, value))
        return True

    def call(self, name, *args):
        return self.script.call('SEAIShield::' + name, *args)

    def clock(self, value):
        self.script.set('$SEAI::clock', value)

    def choose(self, slot=1, target=200, tx=0, ty=100, sx=0, sy=0):
        return self.call('choose', slot, target, tx, ty, sx, sy)

    def test_reset_and_slot_isolation(self):
        for slot in (1, 2, 3):
            self.call('note', slot, 200 + slot, slot, -100)
            self.script.set('$SEAIShield::owned', True, slot)
        self.call('reset', 2)
        self.assertFalse(self.script.get('$SEAIShield::owned', 2))
        for slot in (1, 3):
            self.assertTrue(self.script.get('$SEAIShield::owned', slot))
            self.assertIn(200 + slot, [self.script.get('$SEAIShield::attacker', slot * 4 + i) for i in range(4)])
        self.assertTrue(all(self.script.get('$SEAIShield::attacker', 8 + i) == 0 for i in range(4)))

    def test_burst_deduplicates_attacker_and_refreshes_position(self):
        for tick in range(5):
            self.clock(tick)
            for _ in range(7):
                self.call('note', 1, 201, tick, -100)
        occupied = [i for i in range(4, 8) if self.script.get('$SEAIShield::attacker', i) > 0]
        self.assertEqual(len(occupied), 1)
        self.assertEqual(self.script.get('$SEAIShield::hitTick', occupied[0]), 4)
        self.assertEqual(self.script.get('$SEAIShield::hitX', occupied[0]), 4)
        self.assertEqual(self.script.get('$SEAIShield::overflowUntil', 1), 0)

    def test_four_entries_and_fifth_overflow_force_balance(self):
        self.choose()
        self.clock(3)
        for ident in range(200, 204):
            self.call('note', 1, ident, 0, 100)
        self.assertEqual(self.choose(), 0.6)
        self.call('note', 1, 204, 100, 0)
        self.assertEqual(self.script.get('$SEAIShield::overflowUntil', 1), 9)
        self.assertEqual(self.choose(), 0)
        self.assertEqual(len({self.script.get('$SEAIShield::attacker', i) for i in range(4, 8)}), 4)

    def test_expired_entries_are_reused(self):
        for ident in range(200, 204):
            self.call('note', 1, ident, 0, 100)
        self.clock(7)
        self.call('note', 1, 204, 0, -100)
        self.assertIn(204, [self.script.get('$SEAIShield::attacker', i) for i in range(4, 8)])
        self.assertEqual(self.script.get('$SEAIShield::overflowUntil', 1), 0)

    def test_initial_focus_delay_and_target_change(self):
        self.assertEqual(self.choose(), 0)
        self.clock(2)
        self.assertEqual(self.choose(), 0)
        self.clock(3)
        self.assertEqual(self.choose(), 0.6)
        self.assertEqual(self.choose(target=201, ty=-100), 0)
        self.clock(5)
        self.assertEqual(self.choose(target=201, ty=-100), 0)
        self.clock(6)
        self.assertEqual(self.choose(target=201, ty=-100), 0.6)

    def test_no_target_or_degenerate_direction_balances(self):
        self.choose()
        self.clock(10)
        self.assertEqual(self.choose(), 0.6)
        self.assertEqual(self.choose(tx=0, ty=0), 0)
        self.assertEqual(self.choose(target=0), 0)

    def test_front_side_and_rear_threat_geometry(self):
        for degrees in (0, 30, 59, 61, 90, 120, 180, 240, 300, 301, 330):
            with self.subTest(degrees=degrees):
                radians = math.radians(degrees)
                actual = self.call('spread', 0, 100, 100 * math.sin(radians), 100 * math.cos(radians))
                angular = min(degrees, 360 - degrees)
                if angular == 60:
                    continue  # Exact boundary is floating-point implementation dependent.
                self.assertEqual(actual, angular > 60)
        self.assertTrue(self.call('spread', 0, 0, 0, 100))
        self.assertTrue(self.call('spread', 0, 100, 0, 0))

    def test_rear_hit_balances_immediately_and_expires_after_six_ticks(self):
        self.choose()
        self.clock(3)
        self.assertEqual(self.choose(), 0.6)
        self.call('note', 1, 201, 0, -100)
        for tick in range(3, 10):
            self.clock(tick)
            self.assertEqual(self.choose(), 0)
        self.clock(10)
        self.assertEqual(self.choose(), 0)  # Last spread at 9 delays focus through 11.
        self.clock(12)
        self.assertEqual(self.choose(), 0.6)

    def test_destroyed_attacker_removed_from_every_slot(self):
        for slot in (1, 2, 3):
            self.call('note', slot, 201, 0, -100)
        self.call('destroyed', 201)
        self.assertTrue(all(self.script.get('$SEAIShield::attacker', index) == 0 for index in range(4, 16)))

    def test_rotation_matches_atan2_all_quadrants_and_hull_headings(self):
        worst = 0
        for angle in range(0, 360, 2):
            dx, dy = 100 * math.sin(math.radians(angle)), 100 * math.cos(math.radians(angle))
            for heading in (-math.pi, -2.0, -math.pi / 2, -0.1, 0, 0.1, math.pi / 2, 2.0, math.pi):
                actual = self.call('rotation', dx, dy, heading)
                expected = ((math.atan2(-dx, dy) - heading) / math.tau) % 1
                error = abs((actual - expected + 0.5) % 1 - 0.5) * 360
                worst = max(worst, error)
                self.assertGreaterEqual(actual, 0, (angle, heading, actual))
                self.assertLess(actual, 1, (angle, heading, actual))
                self.assertLess(error, 1, (angle, heading, actual, expected))
        self.assertLess(worst, 0.6)

    def test_attack_callback_records_only_valid_squadmate_victim(self):
        self.call('onAttacked', 999, 201)
        self.assertTrue(all(self.script.get('$SEAIShield::attacker', index) == 0 for index in range(4, 16)))
        self.call('onAttacked', 102, 201)
        self.assertIn(201, [self.script.get('$SEAIShield::attacker', index) for index in range(8, 12)])
        self.assertTrue(all(self.script.get('$SEAIShield::attacker', index) == 0 for index in range(4, 8)))

    def test_tick_shadow_emits_no_actions_or_readback_obligations(self):
        self.script.set('$SEAIConfig::Mode', 'shadow')
        self.call('tick', 1, 200)
        self.clock(3)
        self.call('tick', 1, 200)
        self.assertEqual(self.issues, [])
        self.assertFalse(self.script.get('$SEAIShield::pending', 1))
        self.assertFalse(self.script.get('$SEAIShield::owned', 1))

    def test_no_modulator_or_invalid_recipient_emits_no_actions(self):
        self.components[101] = []
        self.call('tick', 1, 200)
        self.components[101] = [840]
        self.valid[1] = False
        self.call('tick', 1, 200)
        self.assertEqual(self.issues, [])

    def test_lost_modulator_clears_owned_pending_without_more_actions(self):
        self.call('tick', 1, 200)
        self.assertTrue(self.script.get('$SEAIShield::pending', 1))
        issued = len(self.issues)
        self.components[101] = []
        self.clock(1)
        self.call('tick', 1, 200)
        self.assertEqual(len(self.issues), issued)
        self.assertFalse(self.script.get('$SEAIShield::pending', 1))
        self.assertFalse(self.script.get('$SEAIShield::owned', 1))

    def test_three_failed_readbacks_disable_and_attempt_balance(self):
        self.actual[101] = 1  # Fixture always disagrees with expected balanced focus.
        for tick in range(4):
            self.clock(tick)
            self.call('tick', 1, 0)
        self.assertTrue(self.script.get('$SEAIShield::disabled', 1))
        self.assertEqual(self.script.get('$SEAIShield::failures', 1), 3)
        self.assertEqual(self.issues[-1], (1, 'shield_focus', 0))
        issued = len(self.issues)
        self.clock(4)
        self.call('tick', 1, 0)
        self.assertEqual(len(self.issues), issued)

    def test_successful_readback_resets_failure_streak(self):
        self.actual[101] = 1
        for tick in (0, 1, 2):
            self.clock(tick)
            self.call('tick', 1, 0)
        self.assertEqual(self.script.get('$SEAIShield::failures', 1), 2)
        self.actual[101] = 0
        self.clock(3)
        self.call('tick', 1, 0)
        self.assertEqual(self.script.get('$SEAIShield::failures', 1), 0)
        self.assertFalse(self.script.get('$SEAIShield::disabled', 1))

    def test_focus_sets_rotation_before_focus_without_retargeting(self):
        self.call('tick', 1, 200)
        self.clock(3)
        self.call('tick', 1, 200)
        self.assertEqual([item[1] for item in self.issues[-2:]], ['shield_rotate', 'shield_focus'])
        self.assertEqual(self.issues[-1][2], 0.6)


if __name__ == '__main__':
    unittest.main(verbosity=2)
