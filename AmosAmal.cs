using System;
using System.Collections.Generic;
using System.Text;

namespace AmosLikeBasic;

// AMAL, AMOS's animation language: little programs that move bobs, sprites and screens by
// themselves, one step every frame, while the BASIC program does other things. Only capital
// letters count in AMAL ("Jump Fly" is "J F"), so the lower case letters are dropped first.
//
//   A n,(image,frames)...   animate: show each image for so many frames, n times (0: for ever);
//                           runs on its own while the program goes on
//   M dx,dy,steps           move dx, dy in so many frames (the program waits for it)
//   L R0=expr               let; registers R0-R9 (the channel's own), RA-RZ (Amreg), X, Y, A (image)
//   I cond J label          if the condition holds, jump
//   J label                 jump; a label is a capital letter and a colon, "S:"
//   F R0=a T b ... N        a loop
//   P                       pause until the next frame
//   E, X                    end
//   expressions: numbers, registers, + - * / & | < > = <>, Z(n) random, XM YM mouse, K1 K2
//   mouse keys, J0 J1 joysticks
public sealed class AmalChannel
{
    public readonly int Number;
    public string Kind = "Bob";               // Bob, Sprite, Screen Display, Screen Offset, Rainbow
    public int Target;
    public bool On;
    public readonly int[] R = new int[10];
    private string _code = "";
    private int _pc;
    private readonly Dictionary<char, int> _labels = new();
    // A move in progress
    private int _moveDx, _moveDy, _moveSteps, _moveDone, _moveFromX, _moveFromY;
    // The animation, which runs beside the program
    private readonly List<(string Image, int Frames)> _anim = new();
    private int _animCount, _animIndex, _animTimer, _animRound;
    private bool _animOn;
    private readonly Stack<(int Reg, int End, int Pc)> _fors = new();
    private static readonly Random Rng = new();

    public AmalChannel(int number) => Number = number;

    public void SetProgram(string program)
    {
        var sb = new StringBuilder();
        foreach (char c in program)
            if (!(c >= 'a' && c <= 'z') && c != ' ' && c != '\t') sb.Append(c);
        _code = sb.ToString();
        _labels.Clear();
        for (int i = 0; i + 1 < _code.Length; i++)
            if (_code[i] >= 'A' && _code[i] <= 'Z' && _code[i + 1] == ':' && (i == 0 || !char.IsLetterOrDigit(_code[i - 1])))
                _labels[_code[i]] = i + 2;
        _pc = 0;
        _moveSteps = 0;
        _animOn = false;
        _fors.Clear();
    }

    // One frame: the animation steps, then the program runs until it pauses
    public void Tick(IAmalTarget t)
    {
        if (!On) return;
        if (_animOn && _anim.Count > 0)
        {
            if (--_animTimer <= 0)
            {
                _animIndex++;
                if (_animIndex >= _anim.Count)
                {
                    _animIndex = 0;
                    if (_animCount > 0 && ++_animRound >= _animCount) { _animOn = false; }
                }
                if (_animOn) ShowFrame(t);
            }
        }
        if (_moveSteps > 0)
        {
            _moveDone++;
            t.SetX(this, _moveFromX + _moveDx * _moveDone / _moveSteps);
            t.SetY(this, _moveFromY + _moveDy * _moveDone / _moveSteps);
            if (_moveDone < _moveSteps) return;
            _moveSteps = 0;
        }
        for (int guard = 0; guard < 200 && _pc < _code.Length; guard++)
        {
            char c = _code[_pc];
            if (c is ';' or ',' or ':' || c >= 'A' && c <= 'Z' && _pc + 1 < _code.Length && _code[_pc + 1] == ':')
            {
                _pc += c >= 'A' && c <= 'Z' ? 2 : 1;
                continue;
            }
            _pc++;
            switch (c)
            {
                case 'P': return;
                case 'E': case 'X': _pc = _code.Length; return;
                case 'J': Jump(); break;
                case 'I':
                {
                    int cond = Expr(t);
                    Skip(';');
                    if (_pc < _code.Length && _code[_pc] == 'J') { _pc++; if (cond != 0) Jump(); else SkipLabel(); }
                    break;
                }
                case 'L': Let(t); break;
                case 'F':
                {
                    int reg = RegisterAt();
                    Skip('=');
                    int start = Expr(t);
                    if (_pc < _code.Length && _code[_pc] == 'T') _pc++;
                    int end = Expr(t);
                    SetReg(t, reg, start);
                    _fors.Push((reg, end, _pc));
                    break;
                }
                case 'N':
                {
                    RegisterAt();
                    if (_fors.Count == 0) break;
                    var (reg, end, at) = _fors.Peek();
                    int v = GetReg(t, reg) + 1;
                    SetReg(t, reg, v);
                    if (v <= end) _pc = at; else _fors.Pop();
                    break;
                }
                case 'M':
                {
                    _moveDx = Expr(t); Skip(',');
                    _moveDy = Expr(t); Skip(',');
                    _moveSteps = Math.Max(1, Expr(t));
                    _moveFromX = t.GetX(this); _moveFromY = t.GetY(this);
                    _moveDone = 0;
                    // The first step is taken this frame, and a move always takes at least one frame
                    _moveDone++;
                    t.SetX(this, _moveFromX + _moveDx * _moveDone / _moveSteps);
                    t.SetY(this, _moveFromY + _moveDy * _moveDone / _moveSteps);
                    if (_moveDone >= _moveSteps) _moveSteps = 0;
                    return;
                }
                case 'A':
                {
                    if (_pc < _code.Length && _code[_pc] == 'U') { SkipBlock(); break; }   // AUtotest
                    _animCount = Expr(t);
                    Skip(',');
                    _anim.Clear();
                    while (_pc < _code.Length && _code[_pc] == '(')
                    {
                        int close = FindClose(_pc);
                        var inner = _code[(_pc + 1)..close];
                        int comma = TopComma(inner);
                        _anim.Add((comma >= 0 ? inner[..comma] : inner, comma >= 0 ? EvalText(inner[(comma + 1)..], t) : 1));
                        _pc = close + 1;
                    }
                    _animIndex = 0; _animRound = 0; _animOn = _anim.Count > 0;
                    if (_animOn) ShowFrame(t);
                    break;
                }
                case 'O': case 'W': case 'D': break;   // On, Wait, Direct: nothing to do here
                default: break;
            }
        }
    }

    private void ShowFrame(IAmalTarget t)
    {
        var (image, frames) = _anim[_animIndex];
        t.SetImage(this, EvalText(image, t));
        _animTimer = Math.Max(1, frames);
    }

    private int EvalText(string text, IAmalTarget t)
    {
        var (code, pc) = (_code, _pc);
        _code = text; _pc = 0;
        int v = Expr(t);
        _code = code; _pc = pc;
        return v;
    }

    private void Jump()
    {
        if (_pc < _code.Length && _labels.TryGetValue(_code[_pc], out var at)) _pc = at;
        else SkipLabel();
    }

    private void SkipLabel() { if (_pc < _code.Length && char.IsLetter(_code[_pc])) _pc++; }
    private void Skip(char c) { while (_pc < _code.Length && _code[_pc] == c) _pc++; }

    private void SkipBlock()
    {
        int open = _code.IndexOf('(', _pc);
        _pc = open < 0 ? _code.Length : FindClose(open) + 1;
    }

    private int FindClose(int open)
    {
        int depth = 0;
        for (int i = open; i < _code.Length; i++)
        {
            if (_code[i] == '(') depth++;
            else if (_code[i] == ')' && --depth == 0) return i;
        }
        return _code.Length - 1;
    }

    private static int TopComma(string s)
    {
        int depth = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '(') depth++;
            else if (s[i] == ')') depth--;
            else if (s[i] == ',' && depth == 0) return i;
        }
        return -1;
    }

    // ── Registers: 0-9 R0-R9, 10-35 RA-RZ, 100 X, 101 Y, 102 A ─────────────
    private int RegisterAt()
    {
        if (_pc >= _code.Length) return -1;
        char c = _code[_pc];
        if (c == 'R' && _pc + 1 < _code.Length)
        {
            char d = _code[_pc + 1];
            if (char.IsDigit(d)) { _pc += 2; return d - '0'; }
            if (d >= 'A' && d <= 'Z') { _pc += 2; return 10 + d - 'A'; }
        }
        if (c == 'X' && !(_pc + 1 < _code.Length && _code[_pc + 1] is 'M' or 'H' or 'S')) { _pc++; return 100; }
        if (c == 'Y' && !(_pc + 1 < _code.Length && _code[_pc + 1] is 'M' or 'H' or 'S')) { _pc++; return 101; }
        if (c == 'A') { _pc++; return 102; }
        return -1;
    }

    private int GetReg(IAmalTarget t, int reg) => reg switch
    {
        >= 0 and < 10 => R[reg],
        >= 10 and < 36 => t.Global(reg - 10),
        100 => t.GetX(this),
        101 => t.GetY(this),
        102 => t.GetImage(this),
        _ => 0,
    };

    private void SetReg(IAmalTarget t, int reg, int v)
    {
        switch (reg)
        {
            case >= 0 and < 10: R[reg] = v; break;
            case >= 10 and < 36: t.SetGlobal(reg - 10, v); break;
            case 100: t.SetX(this, v); break;
            case 101: t.SetY(this, v); break;
            case 102: t.SetImage(this, v); break;
        }
    }

    private void Let(IAmalTarget t)
    {
        int reg = RegisterAt();
        Skip('=');
        int v = Expr(t);
        if (reg >= 0) SetReg(t, reg, v);
    }

    // ── Expressions, from left to right as in AMAL ────────────────────────
    private int Expr(IAmalTarget t)
    {
        int v = Term(t);
        while (_pc < _code.Length)
        {
            char c = _code[_pc];
            if (c == '<' && _pc + 1 < _code.Length && _code[_pc + 1] == '>') { _pc += 2; v = v != Term(t) ? -1 : 0; }
            else if (c == '<') { _pc++; v = v < Term(t) ? -1 : 0; }
            else if (c == '>') { _pc++; v = v > Term(t) ? -1 : 0; }
            else if (c == '=') { _pc++; v = v == Term(t) ? -1 : 0; }
            else if (c == '+') { _pc++; v += Term(t); }
            else if (c == '-') { _pc++; v -= Term(t); }
            else if (c == '*') { _pc++; v *= Term(t); }
            else if (c == '/') { _pc++; int d = Term(t); v = d == 0 ? 0 : v / d; }
            else if (c == '&') { _pc++; v &= Term(t); }
            else if (c == '|') { _pc++; v |= Term(t); }
            else break;
        }
        return v;
    }

    private int Term(IAmalTarget t)
    {
        if (_pc >= _code.Length) return 0;
        char c = _code[_pc];
        if (c == '-') { _pc++; return -Term(t); }
        if (c == '(') { _pc++; int v = Expr(t); Skip(')'); return v; }
        if (char.IsDigit(c))
        {
            int v = 0;
            while (_pc < _code.Length && char.IsDigit(_code[_pc])) v = v * 10 + (_code[_pc++] - '0');
            return v;
        }
        if (c == 'Z' && _pc + 1 < _code.Length && _code[_pc + 1] == '(')
        {
            _pc += 2; int n = Expr(t); Skip(')');
            return n <= 0 ? 0 : Rng.Next(n + 1);
        }
        if (c == 'X' && _pc + 1 < _code.Length && _code[_pc + 1] == 'M') { _pc += 2; return t.MouseX; }
        if (c == 'Y' && _pc + 1 < _code.Length && _code[_pc + 1] == 'M') { _pc += 2; return t.MouseY; }
        if (c == 'K' && _pc + 1 < _code.Length && char.IsDigit(_code[_pc + 1]))
        {
            int k = _code[_pc + 1] - '0'; _pc += 2;
            return (t.MouseKeys & k) != 0 ? -1 : 0;
        }
        if (c == 'J' && _pc + 1 < _code.Length && char.IsDigit(_code[_pc + 1])) { _pc += 2; return t.Joystick; }
        int reg = RegisterAt();
        if (reg >= 0) return GetReg(t, reg);
        _pc++;
        return 0;
    }
}

// What an AMAL channel moves, and what it can read
public interface IAmalTarget
{
    int GetX(AmalChannel c);
    int GetY(AmalChannel c);
    int GetImage(AmalChannel c);
    void SetX(AmalChannel c, int v);
    void SetY(AmalChannel c, int v);
    void SetImage(AmalChannel c, int v);
    int Global(int i);
    void SetGlobal(int i, int v);
    int MouseX { get; }
    int MouseY { get; }
    int MouseKeys { get; }
    int Joystick { get; }
}
