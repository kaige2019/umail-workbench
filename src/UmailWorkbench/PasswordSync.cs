using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace UmailWorkbench;

/// <summary>
/// PasswordBox.Password 不是依赖属性，没法直接用 Binding 回填。
/// 这个附加属性负责把绑定源的值写进 PasswordBox，并配合 StaffRow 的 INotifyPropertyChanged 双向同步。
/// </summary>
public static class PasswordSync
{
    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.RegisterAttached(
            "Value",
            typeof(string),
            typeof(PasswordSync),
            new FrameworkPropertyMetadata(null, OnValueChanged));

    public static void SetValue(DependencyObject obj, string value) => obj.SetValue(ValueProperty, value);
    public static string GetValue(DependencyObject obj) => (string)obj.GetValue(ValueProperty);

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not PasswordBox pb) return;
        string newText = e.NewValue as string ?? "";
        if (pb.Password != newText) pb.Password = newText;
    }
}

/// <summary>员工列表的一行。实现 INotifyPropertyChanged 以支持密码回填。</summary>
public class StaffRow : INotifyPropertyChanged
{
    private int _index;
    private string _user = "";
    private string _pass = "";

    public int Index
    {
        get => _index;
        set { _index = value; Raise(nameof(Index)); }
    }

    public string User
    {
        get => _user;
        set { _user = value ?? ""; Raise(nameof(User)); }
    }

    public string Pass
    {
        get => _pass;
        set { _pass = value ?? ""; Raise(nameof(Pass)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
