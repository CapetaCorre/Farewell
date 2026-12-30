using System;
using System.Reflection;
using System.Reflection.Emit;

/// <summary>
/// Le e escreve um campo privado do jogo. FieldInfo.GetValue/SetValue aloca memoria a cada chamada quando o
/// campo e float, bool ou vetor; nos patches que rodam por osso, por texto de dano e por brilho em todo
/// quadro isso virava lixo para o coletor. Aqui o acesso e gerado uma vez e depois custa como um campo normal.
/// Se a geracao nao for possivel, volta para a reflexao.
/// </summary>
internal sealed class FieldBox<T, F> where T : class
{
    readonly FieldInfo field;
    Func<T, F> get;
    Action<T, F> set;
    bool getChecked, setChecked;

    public FieldBox(FieldInfo fi)
    {
        field = fi;
        if (fi == null || fi.IsStatic || fi.FieldType != typeof(F) || !fi.DeclaringType.IsAssignableFrom(typeof(T))) return;
        try
        {
            var g = new DynamicMethod("fw_get_" + fi.Name, typeof(F), new Type[] { typeof(T) }, fi.Module, true);
            ILGenerator il = g.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldfld, fi);
            il.Emit(OpCodes.Ret);
            get = (Func<T, F>)g.CreateDelegate(typeof(Func<T, F>));
        }
        catch { get = null; }
        if (fi.IsInitOnly) return;
        try
        {
            var s = new DynamicMethod("fw_set_" + fi.Name, null, new Type[] { typeof(T), typeof(F) }, fi.Module, true);
            ILGenerator il = s.GetILGenerator();
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Ldarg_1);
            il.Emit(OpCodes.Stfld, fi);
            il.Emit(OpCodes.Ret);
            set = (Action<T, F>)s.CreateDelegate(typeof(Action<T, F>));
        }
        catch { set = null; }
    }

    public bool Fast { get { return get != null; } }

    public F Get(T obj)
    {
        if (get != null)
        {
            if (getChecked) return get(obj);
            // Primeira leitura: confere com a reflexao antes de confiar no codigo gerado.
            try
            {
                F value = get(obj);
                if (object.Equals(value, field.GetValue(obj))) { getChecked = true; return value; }
            }
            catch { }
            get = null;
        }
        return (F)field.GetValue(obj);
    }

    public void Set(T obj, F value)
    {
        if (set != null)
        {
            if (setChecked) { set(obj, value); return; }
            try
            {
                set(obj, value);
                if (object.Equals(value, field.GetValue(obj))) { setChecked = true; return; }
            }
            catch { }
            set = null;
        }
        field.SetValue(obj, value);
    }
}
